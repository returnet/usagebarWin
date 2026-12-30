using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using UsageBar.Core.Config;
using UsageBar.Core.Json;
using UsageBar.Core.Logic;
using UsageBar.Core.Models;
using UsageBar.Core.SystemUtil;

namespace UsageBar.Core.Collectors
{
    public sealed class AgyCollector
    {
        public const int CliTimeoutSeconds = 60;
        public const int AppTimeoutSeconds = 25;

        private static readonly Regex PctRegex = new Regex(
            @"^(\d+(\.\d+)?|\.\d+)%$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex HttpPortRegex = new Regex(
            @"listening on \w+ port at (\d+) for HTTP\b(?!S)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex BucketRegex = new Regex(
            @"^(gemini|3p)-(5h|weekly)$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);
        private static readonly Regex ResetCharRegex = new Regex(
            @"^[0-9TZ:.+-]*$",
            RegexOptions.CultureInvariant | RegexOptions.Compiled);

        private readonly AppPaths _paths;
        private readonly IToolDiscovery _discovery;

        public AgyCollector(AppPaths paths, IToolDiscovery discovery)
        {
            _paths = paths;
            _discovery = discovery;
        }

        public static List<UsageRow> ParseAgy(string txt, double nowE)
        {
            UsageRow[] slots = new UsageRow[4];
            if (!string.IsNullOrEmpty(txt))
            {
                string[] lines = txt.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    string[] cols = lines[i].Split('\t');
                    if (cols.Length < 2) continue;
                    string grpName = cols[0].Trim().ToLowerInvariant();
                    string winName = cols[1].Trim().ToLowerInvariant();

                    string grp = null;
                    int baseIdx = -1;
                    if (grpName == "gemini models")
                    {
                        grp = "agy Gemini";
                        baseIdx = 0;
                    }
                    else if (grpName == "claude and gpt models")
                    {
                        grp = "agy Claude/GPT";
                        baseIdx = 2;
                    }
                    if (baseIdx < 0) continue;

                    int offIdx = -1;
                    string lbl = "";
                    if (winName == "five hour limit remaining")
                    {
                        offIdx = 0;
                        lbl = "5h";
                    }
                    else if (winName == "weekly limit remaining")
                    {
                        offIdx = 1;
                        lbl = "7d";
                    }
                    if (offIdx < 0) continue;

                    string pctTxt = cols.Length >= 3 ? cols[2].Trim() : "";
                    UsageRow windowRow = RowModel.ErrorRow(grp, "read_failed", "invalid_usage");
                    windowRow.Label = lbl;
                    if (pctTxt.ToLowerInvariant() == "disabled")
                    {
                        windowRow.ErrorDetail = "quota_disabled";
                    }
                    else if (PctRegex.IsMatch(pctTxt))
                    {
                        double remainingPct;
                        if (double.TryParse(pctTxt.Substring(0, pctTxt.Length - 1), NumberStyles.Float, CultureInfo.InvariantCulture, out remainingPct)
                            && remainingPct >= 0 && remainingPct <= 100)
                        {
                            double? resetE = cols.Length >= 4 ? RowModel.IsoToEpoch(cols[3].Trim()) : null;
                            windowRow = RowModel.MakeRowNumeric(grp, lbl, 100.0 - remainingPct, resetE, nowE, nowE);
                        }
                    }
                    slots[baseIdx + offIdx] = windowRow;
                }
            }

            List<UsageRow> rows = new List<UsageRow>();
            for (int i = 0; i < slots.Length; i++)
            {
                if (slots[i] != null) rows.Add(slots[i]);
            }
            return rows;
        }

        public bool SupportsUsageSubcommand(string agyPath)
        {
            try
            {
                ProcessResult help = JobObjectProcess.RunCommand(agyPath, "--help", _paths.CacheDir, 10, 262144, null, true);
                string combined = (help.Stdout ?? "") + "\n" + (help.Stderr ?? "");
                string[] lines = combined.Replace("\r\n", "\n").Split('\n');
                for (int i = 0; i < lines.Length; i++)
                {
                    if (lines[i].StartsWith("  usage ", StringComparison.Ordinal)) return true;
                }
            }
            catch { }
            return false;
        }

        public ProcessResult RunCliUsage(string agyPath)
        {
            string args = SupportsUsageSubcommand(agyPath) ? "usage" : "-p /usage";
            return JobObjectProcess.RunCommand(agyPath, args, _paths.CacheDir, CliTimeoutSeconds);
        }

        public List<UsageRow> Collect(double nowE, ProcessResult prefetchedCliResult)
        {
            string cliPath = _discovery.FindCli("agy");
            if (string.IsNullOrEmpty(cliPath))
            {
                string serverPath = _discovery.FindAppBinary("agy");
                if (string.IsNullOrEmpty(serverPath))
                {
                    return Absent();
                }
                return CollectFromAppServer(serverPath, nowE);
            }

            ProcessResult res = prefetchedCliResult ?? RunCliUsage(cliPath);
            if (res.TimedOut)
            {
                return Failed("timeout");
            }
            if (res.ExitCode == 127 && string.IsNullOrEmpty(_discovery.FindCli("agy")))
            {
                return Absent();
            }
            if (res.ExitCode != 0)
            {
                return Failed("cli_error", res.ExitCode.ToString(CultureInfo.InvariantCulture));
            }
            List<UsageRow> rows = ParseAgy(res.Stdout, nowE);
            return rows.Count > 0 ? rows : Failed("unparsed");
        }

        private static List<UsageRow> Failed(string code, string detail = "")
        {
            return new List<UsageRow> { RowModel.ErrorRow("agy", code, detail) };
        }

        private static List<UsageRow> Absent()
        {
            return new List<UsageRow> { RowModel.AbsentRow("agy") };
        }

        public List<UsageRow> CollectFromAppServer(string serverPath, double nowE)
        {
            string dataDir = _paths.AntigravityTempDir;
            try { Directory.CreateDirectory(dataDir); } catch { }

            byte[] tokenBytes = new byte[16];
            using (RNGCryptoServiceProvider rng = new RNGCryptoServiceProvider())
            {
                rng.GetBytes(tokenBytes);
            }
            string token = AtomicFile.ToHex(tokenBytes);

            Dictionary<string, string> env = new Dictionary<string, string>(StringComparer.Ordinal);
            env["ANTIGRAVITY_SERVER_CSRF_TOKEN"] = token;

            string args = JobObjectProcess.JoinArgs(
                "--standalone",
                "--exit_on_stdin_close",
                "--override_ide_name=antigravity",
                "--override_user_agent_name=antigravity",
                "--subclient_type=hub",
                "--http_server_port=0",
                "--https_server_port=0",
                "--app_data_dir=antigravity",
                "--disable_telemetry",
                "--gemini_dir=" + dataDir);

            double deadline = AtomicFile.MonotonicSeconds() + AppTimeoutSeconds;

            using (JobObjectHandle job = new JobObjectHandle())
            using (Process proc = new Process())
            {
                proc.StartInfo = JobObjectProcess.CreateStartInfo(serverPath, args, dataDir, env);
                try
                {
                    if (!proc.Start()) return Failed("read_failed");
                }
                catch
                {
                    return Failed("read_failed");
                }
                job.Assign(proc);

                int detectedPort = 0;
                object portLock = new object();
                ManualResetEvent portFound = new ManualResetEvent(false);

                Action<string> scanLine = line =>
                {
                    if (string.IsNullOrEmpty(line)) return;
                    Match m = HttpPortRegex.Match(line);
                    if (m.Success)
                    {
                        int p;
                        if (int.TryParse(m.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out p) && p > 0 && p < 65536)
                        {
                            lock (portLock)
                            {
                                if (detectedPort == 0)
                                {
                                    detectedPort = p;
                                    portFound.Set();
                                }
                            }
                        }
                    }
                };

                StartScanner(proc.StandardOutput, scanLine);
                StartScanner(proc.StandardError, scanLine);

                string tsvResult = "";
                string planName = "";
                bool signedOut = false;
                bool failed = true;
                bool timedOut = false;

                try
                {
                    while (AtomicFile.MonotonicSeconds() < deadline)
                    {
                        if (portFound.WaitOne(50)) break;
                        if (proc.HasExited) break;
                    }

                    int port;
                    lock (portLock) { port = detectedPort; }

                    if (port == 0 && AtomicFile.MonotonicSeconds() >= deadline)
                    {
                        timedOut = true;
                    }
                    else if (port > 0)
                    {
                        string baseUrl = "http://127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
                        tsvResult = QueryAppServer(baseUrl, token, out planName, out signedOut, out failed);
                    }
                }
                catch
                {
                    failed = true;
                }
                finally
                {
                    try { proc.StandardInput.Close(); } catch { }
                    job.Terminate(0);
                    try { if (!proc.WaitForExit(1000)) proc.Kill(); } catch { }
                    portFound.Close();
                }

                if (timedOut) return Failed("timeout");
                if (signedOut) return Failed("signed_out");
                if (failed || string.IsNullOrEmpty(tsvResult)) return Failed("read_failed");

                List<UsageRow> rows = ParseAgy(tsvResult, nowE);
                if (rows.Count == 0) return Failed("unparsed");
                if (!string.IsNullOrEmpty(planName))
                {
                    rows[0].Plan = RowModel.ValidPlan(planName);
                }
                return rows;
            }
        }

        private static void StartScanner(StreamReader reader, Action<string> scanLine)
        {
            Thread t = new Thread(() =>
            {
                try
                {
                    string line;
                    while ((line = reader.ReadLine()) != null) scanLine(line);
                }
                catch { }
            });
            t.IsBackground = true;
            t.Start();
        }

        public static string QueryAppServer(string baseUrl, string csrfToken, out string planName, out bool signedOut, out bool failed)
        {
            planName = "";
            signedOut = false;
            failed = true;

            HttpClientHandler handler = new HttpClientHandler();
            handler.UseProxy = false;
            using (HttpClient client = new HttpClient(handler))
            {
                client.Timeout = TimeSpan.FromSeconds(15);
                string messageBody;
                Dictionary<string, object> quota = PostLanguageServer(client, baseUrl, "RetrieveUserQuotaSummary", csrfToken, out messageBody);

                StringBuilder sb = new StringBuilder();
                Dictionary<string, object> respObj;
                List<object> groups;
                if (JsonCodec.TryGetObject(quota, "response", out respObj) && JsonCodec.TryGetArray(respObj, "groups", out groups))
                {
                    for (int g = 0; g < groups.Count; g++)
                    {
                        Dictionary<string, object> grp = groups[g] as Dictionary<string, object>;
                        List<object> buckets;
                        if (!JsonCodec.TryGetArray(grp, "buckets", out buckets)) continue;
                        for (int b = 0; b < buckets.Count; b++)
                        {
                            Dictionary<string, object> bucket = buckets[b] as Dictionary<string, object>;
                            string bucketId;
                            if (!JsonCodec.TryGetString(bucket, "bucketId", out bucketId)) continue;
                            Match bm = BucketRegex.Match(bucketId);
                            if (!bm.Success) continue;

                            string resetStr = "";
                            string tmpReset;
                            if (JsonCodec.TryGetString(bucket, "resetTime", out tmpReset)) resetStr = tmpReset;
                            if (!ResetCharRegex.IsMatch(resetStr)) continue;

                            double rest;
                            if (!JsonCodec.TryGetDouble(bucket, "remainingFraction", out rest))
                            {
                                // Protobuf JSON omits 0. A present resetTime means the bucket is in use at 0%.
                                if (resetStr.Length > 0) rest = 0;
                                else continue;
                            }
                            string groupLabel = bm.Groups[1].Value == "gemini" ? "Gemini Models" : "Claude and GPT models";
                            string winLabel = bm.Groups[2].Value == "5h" ? "Five Hour Limit Remaining" : "Weekly Limit Remaining";
                            sb.Append(groupLabel);
                            sb.Append('\t');
                            sb.Append(winLabel);
                            sb.Append('\t');
                            sb.Append((100.0 * rest).ToString("0.0000", CultureInfo.InvariantCulture));
                            sb.Append("%\t");
                            sb.Append(resetStr);
                            sb.Append('\n');
                        }
                    }
                }

                if (sb.Length > 0)
                {
                    failed = false;
                    try
                    {
                        string statusBody;
                        Dictionary<string, object> status = PostLanguageServer(client, baseUrl, "GetUserStatus", csrfToken, out statusBody);
                        Dictionary<string, object> userStatus, userTier;
                        string tierName;
                        if (JsonCodec.TryGetObject(status, "userStatus", out userStatus) &&
                            JsonCodec.TryGetObject(userStatus, "userTier", out userTier) &&
                            JsonCodec.TryGetString(userTier, "name", out tierName))
                        {
                            planName = RowModel.ValidPlan(tierName);
                        }
                    }
                    catch { }
                    return sb.ToString();
                }

                if (!string.IsNullOrEmpty(messageBody) &&
                    messageBody.IndexOf("not logged in", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    signedOut = true;
                    failed = false;
                    return "";
                }
            }
            return "";
        }

        private static Dictionary<string, object> PostLanguageServer(HttpClient client, string baseUrl, string method, string csrfToken, out string rawBody)
        {
            rawBody = "";
            string url = baseUrl.TrimEnd('/') + "/exa.language_server_pb.LanguageServerService/" + method;
            using (HttpRequestMessage req = new HttpRequestMessage(HttpMethod.Post, url))
            {
                req.Headers.TryAddWithoutValidation("x-codeium-csrf-token", csrfToken);
                req.Content = new StringContent("{}", Encoding.UTF8, "application/json");
                using (HttpResponseMessage resp = client.SendAsync(req).GetAwaiter().GetResult())
                {
                    rawBody = resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    if (!resp.IsSuccessStatusCode) return null;
                    return JsonCodec.TryParse(rawBody) as Dictionary<string, object>;
                }
            }
        }
    }
}
