using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace UsageBar.Core.Accounting
{
    public sealed class WinSqlite3 : IDisposable
    {
        public const int SQLITE_OK = 0;
        public const int SQLITE_ROW = 100;
        public const int SQLITE_DONE = 101;

        public const int SQLITE_OPEN_READONLY = 0x00000001;
        public const int SQLITE_OPEN_READWRITE = 0x00000002;
        public const int SQLITE_OPEN_CREATE = 0x00000004;
        public const int SQLITE_OPEN_URI = 0x00000040;

        public const int SQLITE_NULL = 5;

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int sqlite3_open_v2(byte[] filename, out IntPtr ppDb, int flags, IntPtr zVfs);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int sqlite3_close_v2(IntPtr db);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int sqlite3_busy_timeout(IntPtr db, int ms);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr callback, IntPtr arg, out IntPtr errMsg);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern void sqlite3_free(IntPtr ptr);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int sqlite3_prepare_v2(IntPtr db, byte[] zSql, int nByte, out IntPtr ppStmt, IntPtr pzTail);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int sqlite3_step(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern IntPtr sqlite3_column_blob(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int sqlite3_column_bytes(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern long sqlite3_column_int64(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int sqlite3_column_type(IntPtr stmt, int iCol);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int sqlite3_finalize(IntPtr stmt);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int sqlite3_bind_int64(IntPtr stmt, int index, long value);

        [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Winapi)]
        private static extern int sqlite3_bind_blob(IntPtr stmt, int index, byte[] value, int n, IntPtr destructor);

        private IntPtr _db;

        private WinSqlite3(IntPtr db)
        {
            _db = db;
        }

        private static byte[] ToUtf8Z(string s)
        {
            byte[] raw = Encoding.UTF8.GetBytes(s);
            byte[] z = new byte[raw.Length + 1];
            Buffer.BlockCopy(raw, 0, z, 0, raw.Length);
            return z;
        }

        public static string ToFileUri(string path, bool immutable)
        {
            string normalized = Path.GetFullPath(path).Replace('\\', '/');
            StringBuilder sb = new StringBuilder("file:///");
            for (int i = 0; i < normalized.Length; i++)
            {
                char c = normalized[i];
                if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') ||
                    c == '/' || c == ':' || c == '_' || c == '.' || c == '-')
                {
                    sb.Append(c);
                }
                else
                {
                    byte[] utf8 = Encoding.UTF8.GetBytes(new[] { c });
                    for (int b = 0; b < utf8.Length; b++)
                    {
                        sb.Append('%');
                        sb.Append(utf8[b].ToString("X2"));
                    }
                }
            }
            sb.Append(immutable ? "?mode=ro&immutable=1" : "?mode=ro");
            return sb.ToString();
        }

        public static WinSqlite3 OpenReadOnly(string path)
        {
            bool hasWal = false;
            try
            {
                string walPath = path + "-wal";
                if (File.Exists(walPath))
                {
                    FileInfo wi = new FileInfo(walPath);
                    hasWal = wi.Length > 0;
                }
            }
            catch { }

            string uri = ToFileUri(path, !hasWal);
            IntPtr db;
            int rc = sqlite3_open_v2(ToUtf8Z(uri), out db, SQLITE_OPEN_READONLY | SQLITE_OPEN_URI, IntPtr.Zero);
            if (rc != SQLITE_OK)
            {
                if (db != IntPtr.Zero) sqlite3_close_v2(db);
                throw new InvalidOperationException("sqlite3_open_v2 failed with rc=" + rc);
            }
            sqlite3_busy_timeout(db, 100);
            return new WinSqlite3(db);
        }

        public static WinSqlite3 OpenReadWriteCreate(string path)
        {
            IntPtr db;
            int rc = sqlite3_open_v2(ToUtf8Z(path), out db, SQLITE_OPEN_READWRITE | SQLITE_OPEN_CREATE, IntPtr.Zero);
            if (rc != SQLITE_OK)
            {
                if (db != IntPtr.Zero) sqlite3_close_v2(db);
                throw new InvalidOperationException("sqlite3_open_v2 (rw) failed with rc=" + rc);
            }
            sqlite3_busy_timeout(db, 500);
            return new WinSqlite3(db);
        }

        public void Exec(string sql)
        {
            IntPtr errMsg;
            int rc = sqlite3_exec(_db, ToUtf8Z(sql), IntPtr.Zero, IntPtr.Zero, out errMsg);
            if (errMsg != IntPtr.Zero) sqlite3_free(errMsg);
            if (rc != SQLITE_OK)
            {
                throw new InvalidOperationException("sqlite3_exec failed with rc=" + rc + ": " + sql);
            }
        }

        public void TryExec(string sql)
        {
            try { Exec(sql); }
            catch { }
        }

        public Statement Prepare(string sql)
        {
            byte[] zSql = ToUtf8Z(sql);
            IntPtr stmt;
            int rc = sqlite3_prepare_v2(_db, zSql, zSql.Length, out stmt, IntPtr.Zero);
            if (rc != SQLITE_OK)
            {
                throw new InvalidOperationException("sqlite3_prepare_v2 failed with rc=" + rc);
            }
            return new Statement(stmt);
        }

        public void Dispose()
        {
            if (_db != IntPtr.Zero)
            {
                sqlite3_close_v2(_db);
                _db = IntPtr.Zero;
            }
        }

        public sealed class Statement : IDisposable
        {
            private IntPtr _stmt;

            public Statement(IntPtr stmt)
            {
                _stmt = stmt;
            }

            public int Step()
            {
                return sqlite3_step(_stmt);
            }

            public void BindInt64(int index, long value)
            {
                int rc = sqlite3_bind_int64(_stmt, index, value);
                if (rc != SQLITE_OK) throw new InvalidOperationException("sqlite3_bind_int64 failed: " + rc);
            }

            public void BindBlob(int index, byte[] data)
            {
                // SQLITE_TRANSIENT = (IntPtr)(-1)
                int rc = sqlite3_bind_blob(_stmt, index, data, data.Length, new IntPtr(-1));
                if (rc != SQLITE_OK) throw new InvalidOperationException("sqlite3_bind_blob failed: " + rc);
            }

            public bool IsNull(int col)
            {
                return sqlite3_column_type(_stmt, col) == SQLITE_NULL;
            }

            public long GetInt64(int col)
            {
                return sqlite3_column_int64(_stmt, col);
            }

            public byte[] GetBlob(int col)
            {
                if (IsNull(col)) return null;
                int len = sqlite3_column_bytes(_stmt, col);
                if (len <= 0) return new byte[0];
                IntPtr ptr = sqlite3_column_blob(_stmt, col);
                if (ptr == IntPtr.Zero) return new byte[0];
                byte[] buf = new byte[len];
                Marshal.Copy(ptr, buf, 0, len);
                return buf;
            }

            public void Dispose()
            {
                if (_stmt != IntPtr.Zero)
                {
                    sqlite3_finalize(_stmt);
                    _stmt = IntPtr.Zero;
                }
            }
        }
    }
}
