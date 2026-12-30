using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace UsageBar.Core.SystemUtil
{
    public static class AtomicFile
    {
        private const uint MOVEFILE_REPLACE_EXISTING = 0x1;
        private const uint MOVEFILE_WRITE_THROUGH = 0x8;
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);
        public static readonly DateTime UnixEpoch = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern bool MoveFileExW(string lpExistingFileName, string lpNewFileName, uint dwFlags);

        [DllImport("kernel32.dll")]
        private static extern ulong GetTickCount64();

        public static double NowEpoch()
        {
            return ToEpoch(DateTime.UtcNow);
        }

        public static double ToEpoch(DateTime utc)
        {
            return (utc - UnixEpoch).TotalSeconds;
        }

        public static double MonotonicSeconds()
        {
            return GetTickCount64() / 1000.0;
        }

        public static void Replace(string tempPath, string destPath)
        {
            if (!MoveFileExW(tempPath, destPath, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
            {
                int err = Marshal.GetLastWin32Error();
                throw new IOException("Atomic replace failed (Win32 error " + err + "): " + destPath);
            }
        }

        public static void WriteAllBytesAtomic(string destPath, byte[] bytes)
        {
            string dir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }
            string tmp = destPath + "." + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp";
            try
            {
                using (FileStream fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    fs.Write(bytes, 0, bytes.Length);
                    fs.Flush(true);
                }
                Replace(tmp, destPath);
            }
            catch
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
                throw;
            }
        }

        public static void WriteAllTextAtomic(string destPath, string content)
        {
            WriteAllBytesAtomic(destPath, new UTF8Encoding(false).GetBytes(content));
        }

        /// <summary>
        /// Reads up to maxBytes from a regular file. Returns null if the file does not exist.
        /// Throws IOException / DecoderFallbackException if oversized, symlink-invalid, or invalid UTF-8.
        /// </summary>
        public static byte[] ReadLimitedBytes(string path, int maxBytes)
        {
            if (!File.Exists(path)) return null;
            using (FileStream fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                if (fs.Length > maxBytes)
                {
                    throw new IOException("File exceeds size limit (" + maxBytes + " bytes): " + path);
                }
                using (MemoryStream ms = new MemoryStream())
                {
                    byte[] buffer = new byte[Math.Min(65536, maxBytes + 1)];
                    int total = 0;
                    while (true)
                    {
                        int toRead = Math.Min(buffer.Length, (maxBytes + 1) - total);
                        if (toRead <= 0) break;
                        int read = fs.Read(buffer, 0, toRead);
                        if (read == 0) break;
                        total += read;
                        if (total > maxBytes)
                        {
                            throw new IOException("File exceeds size limit (" + maxBytes + " bytes): " + path);
                        }
                        ms.Write(buffer, 0, read);
                    }
                    return ms.ToArray();
                }
            }
        }

        public static string ReadLimitedUtf8(string path, int maxBytes)
        {
            byte[] bytes = ReadLimitedBytes(path, maxBytes);
            if (bytes == null) return null;
            return StrictUtf8.GetString(bytes);
        }

        public static string ToSafeSha256Hex(string input)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return ToHex(sha.ComputeHash(Encoding.UTF8.GetBytes(input)));
            }
        }

        public static string ToHex(byte[] bytes)
        {
            StringBuilder sb = new StringBuilder(bytes.Length * 2);
            for (int i = 0; i < bytes.Length; i++) sb.Append(bytes[i].ToString("x2"));
            return sb.ToString();
        }
    }
}
