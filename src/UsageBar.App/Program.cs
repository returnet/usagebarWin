#if !USAGEBAR_TEST_LIBRARY
using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows;
using UsageBar.App.Tray;
using UsageBar.App.UI;
using UsageBar.Core.Collectors;
using UsageBar.Core.Config;
using UsageBar.Core.SystemUtil;

namespace UsageBar.App
{
    public static class Program
    {
        private const string SingleInstanceMutexName = @"Local\UsageBar.AppInstance";
        private const string ShowFlyoutEventName = @"Local\UsageBar.ShowFlyout";

        [STAThread]
        public static int Main(string[] args)
        {
            if (args != null && args.Length > 0)
            {
                string mode = args[0];
                if (mode == "--extract-plan")
                {
                    string outFile = args.Length > 1 ? args[1] : "";
                    return AgyPlanProbe.ExtractPlanFromStdin(outFile);
                }
                if (mode == "--fetch")
                {
                    AppPaths paths = ParsePathsArgs(args);
                    string selfExe = Assembly.GetExecutingAssembly().Location;
                    UsageCollector collector = new UsageCollector(paths, new WindowsToolDiscovery(), selfExe);
                    collector.Run(); // "busy" (another fetch holds the lock) is not a failure
                    return 0;
                }
                if (mode == "--status")
                {
                    return PrintStatus(ParsePathsArgs(args));
                }
                if (mode == "--preview")
                {
                    string outDir = args.Length > 1 ? args[1] : Path.Combine(Environment.CurrentDirectory, "preview");
                    string usageJson = args.Length > 2 ? args[2] : null;
                    PreviewRenderer.RenderAll(outDir, usageJson);
                    return 0;
                }
            }

            return RunTrayApp(args != null && args.Length > 0 && args[0] == TrayController.RestartArg);
        }

        private static AppPaths ParsePathsArgs(string[] args)
        {
            string cacheDir = null;
            string homeDir = null;
            for (int i = 1; i < args.Length - 1; i++)
            {
                if (args[i] == "--cache-dir") cacheDir = args[i + 1];
                else if (args[i] == "--home-dir") homeDir = args[i + 1];
            }
            return new AppPaths(null, cacheDir, homeDir);
        }

        private static bool WaitForExit(Mutex mutex)
        {
            try { return mutex.WaitOne(10000); }
            catch (AbandonedMutexException) { return true; }
        }

        private static int PrintStatus(AppPaths paths)
        {
            try
            {
                try { Console.OutputEncoding = new UTF8Encoding(false); } catch { }
                WindowsToolDiscovery discovery = new WindowsToolDiscovery();
                string[] names = new[] { "claude", "codex", "agy" };
                for (int i = 0; i < names.Length; i++)
                {
                    string cli = discovery.FindCli(names[i]);
                    string app = discovery.FindAppBinary(names[i]);
                    Console.WriteLine(names[i] + ": cli=" + (cli.Length > 0 ? cli : "(none)") + ", app=" + (app.Length > 0 ? app : "(none)"));
                }
                if (File.Exists(paths.UsageCachePath))
                {
                    Console.WriteLine("--- " + paths.UsageCachePath + " ---");
                    Console.WriteLine(File.ReadAllText(paths.UsageCachePath, Encoding.UTF8));
                }
                else
                {
                    Console.WriteLine("cache: (missing) " + paths.UsageCachePath);
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        private static int RunTrayApp(bool restarted)
        {
            bool createdNew;
            using (Mutex mutex = new Mutex(true, SingleInstanceMutexName, out createdNew))
            {
                // After a self-restart the old instance is still exiting, so wait for it instead of giving up.
                if (!createdNew && !(restarted && WaitForExit(mutex)))
                {
                    try
                    {
                        using (EventWaitHandle showEvt = EventWaitHandle.OpenExisting(ShowFlyoutEventName))
                        {
                            showEvt.Set();
                        }
                    }
                    catch { }
                    return 0;
                }

                EventWaitHandle signalEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowFlyoutEventName);
                try
                {
                    Application app = new Application();
                    app.ShutdownMode = ShutdownMode.OnExplicitShutdown;

                    AppPaths paths = new AppPaths();
                    string selfExe = Assembly.GetExecutingAssembly().Location;
                    TrayController controller = new TrayController(paths, selfExe);

                    bool exiting = false;
                    Thread signalThread = new Thread(() =>
                    {
                        while (!exiting)
                        {
                            if (signalEvent.WaitOne(500))
                            {
                                if (!exiting) controller.ShowFlyoutFromSignal();
                            }
                        }
                    });
                    signalThread.IsBackground = true;
                    signalThread.Start();

                    app.Exit += (s, e) =>
                    {
                        exiting = true;
                        signalEvent.Set();
                        controller.Dispose();
                    };

                    app.Run();
                    return 0;
                }
                finally
                {
                    signalEvent.Close();
                }
            }
        }
    }
}
#endif
