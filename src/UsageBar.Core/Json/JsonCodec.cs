using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace UsageBar.Core.Json
{
    public sealed class JsonException : Exception
    {
        public JsonException(string message) : base(message) { }
    }

    public static class JsonCodec
    {
        private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(false, true);

        public static object Parse(byte[] utf8Bytes)
        {
            if (utf8Bytes == null) throw new JsonException("Null JSON bytes");
            string text;
            try
            {
                text = StrictUtf8.GetString(utf8Bytes);
            }
            catch (DecoderFallbackException ex)
            {
                throw new JsonException("Invalid UTF-8: " + ex.Message);
            }
            return Parse(text);
        }

        public static object Parse(string json)
        {
            if (json == null) throw new JsonException("Null JSON string");
            Parser p = new Parser(json);
            p.SkipWhitespace();
            object val = p.ReadValue(0);
            p.SkipWhitespace();
            if (!p.AtEnd)
            {
                throw new JsonException("Unexpected trailing character at index " + p.Index);
            }
            return val;
        }

        public static object TryParse(string json)
        {
            if (string.IsNullOrEmpty(json)) return null;
            try
            {
                return Parse(json);
            }
            catch
            {
                return null;
            }
        }

        public static string Encode(object value, bool indented)
        {
            StringBuilder sb = new StringBuilder();
            WriteValue(sb, value, indented, false, 0);
            return sb.ToString();
        }

        public static byte[] EncodeUtf8(object value, bool indented)
        {
            return new UTF8Encoding(false).GetBytes(Encode(value, indented));
        }

        public static string EncodeCanonical(object value)
        {
            StringBuilder sb = new StringBuilder();
            WriteValue(sb, value, false, true, 0);
            return sb.ToString();
        }

        public static bool TryGetObject(Dictionary<string, object> dict, string key, out Dictionary<string, object> result)
        {
            return TryGet(dict, key, out result);
        }

        public static bool TryGetArray(Dictionary<string, object> dict, string key, out List<object> result)
        {
            return TryGet(dict, key, out result);
        }

        public static bool TryGetString(Dictionary<string, object> dict, string key, out string result)
        {
            return TryGet(dict, key, out result);
        }

        public static bool TryGetBool(Dictionary<string, object> dict, string key, out bool result)
        {
            return TryGet(dict, key, out result);
        }

        private static bool TryGet<T>(Dictionary<string, object> dict, string key, out T result)
        {
            object raw = DictValue(dict, key);
            if (raw is T)
            {
                result = (T)raw;
                return true;
            }
            result = default(T);
            return false;
        }

        public static bool TryGetDouble(Dictionary<string, object> dict, string key, out double result)
        {
            return IsJsonNumber(DictValue(dict, key), out result);
        }

        public static bool IsJsonNumber(object raw, out double result)
        {
            result = 0;
            if (raw is double)
            {
                double d = (double)raw;
                if (double.IsNaN(d) || double.IsInfinity(d)) return false;
                result = d;
                return true;
            }
            if (raw is int)
            {
                result = (int)raw;
                return true;
            }
            if (raw is long)
            {
                result = (long)raw;
                return true;
            }
            if (raw is decimal)
            {
                result = (double)(decimal)raw;
                return true;
            }
            return false;
        }

        public static object DictValue(Dictionary<string, object> dict, string key)
        {
            if (dict == null) return null;
            object raw;
            if (!dict.TryGetValue(key, out raw)) return null;
            return raw;
        }

        private static void WriteValue(StringBuilder sb, object value, bool indented, bool canonical, int depth)
        {
            if (value == null)
            {
                sb.Append("null");
                return;
            }
            string s = value as string;
            if (s != null)
            {
                WriteString(sb, s);
                return;
            }
            if (value is bool)
            {
                sb.Append((bool)value ? "true" : "false");
                return;
            }
            if (value is double)
            {
                double d = (double)value;
                if (double.IsNaN(d) || double.IsInfinity(d))
                {
                    sb.Append("null");
                }
                else if (d == Math.Truncate(d) && d >= -9007199254740992.0 && d <= 9007199254740992.0)
                {
                    sb.Append(((long)d).ToString(CultureInfo.InvariantCulture));
                }
                else
                {
                    sb.Append(d.ToString("R", CultureInfo.InvariantCulture));
                }
                return;
            }
            if (value is int)
            {
                sb.Append(((int)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is long)
            {
                sb.Append(((long)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (value is decimal)
            {
                sb.Append(((decimal)value).ToString(CultureInfo.InvariantCulture));
                return;
            }
            IDictionary<string, object> dict = value as IDictionary<string, object>;
            if (dict != null)
            {
                if (dict.Count == 0)
                {
                    sb.Append("{}");
                    return;
                }
                sb.Append('{');
                List<string> keys = new List<string>(dict.Keys);
                if (canonical)
                {
                    keys.Sort(StringComparer.Ordinal);
                }
                for (int i = 0; i < keys.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    if (indented)
                    {
                        sb.Append('\n');
                        AppendIndent(sb, depth + 1);
                    }
                    WriteString(sb, keys[i]);
                    sb.Append(indented ? ": " : ":");
                    WriteValue(sb, dict[keys[i]], indented, canonical, depth + 1);
                }
                if (indented)
                {
                    sb.Append('\n');
                    AppendIndent(sb, depth);
                }
                sb.Append('}');
                return;
            }
            System.Collections.IList list = value as System.Collections.IList;
            if (list != null)
            {
                if (list.Count == 0)
                {
                    sb.Append("[]");
                    return;
                }
                sb.Append('[');
                for (int i = 0; i < list.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    if (indented)
                    {
                        sb.Append('\n');
                        AppendIndent(sb, depth + 1);
                    }
                    WriteValue(sb, list[i], indented, canonical, depth + 1);
                }
                if (indented)
                {
                    sb.Append('\n');
                    AppendIndent(sb, depth);
                }
                sb.Append(']');
                return;
            }
            WriteString(sb, value.ToString());
        }

        private static void AppendIndent(StringBuilder sb, int depth)
        {
            for (int i = 0; i < depth; i++) sb.Append("  ");
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 0x20)
                        {
                            sb.Append("\\u");
                            sb.Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(c);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        private sealed class Parser
        {
            private const int MaxDepth = 64;
            private readonly string _s;
            public int Index;

            public Parser(string s)
            {
                _s = s;
                Index = 0;
            }

            public bool AtEnd
            {
                get { return Index >= _s.Length; }
            }

            public void SkipWhitespace()
            {
                while (Index < _s.Length)
                {
                    char c = _s[Index];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n')
                    {
                        Index++;
                    }
                    else
                    {
                        break;
                    }
                }
            }

            public object ReadValue(int depth)
            {
                if (depth > MaxDepth) throw new JsonException("JSON nesting too deep");
                if (AtEnd) throw new JsonException("Unexpected end of JSON");
                char c = _s[Index];
                if (c == '{') return ReadObject(depth + 1);
                if (c == '[') return ReadArray(depth + 1);
                if (c == '"') return ReadString();
                if (c == 't') return ReadLiteral("true", true);
                if (c == 'f') return ReadLiteral("false", false);
                if (c == 'n') return ReadLiteral("null", null);
                if (c == '-' || (c >= '0' && c <= '9')) return ReadNumber();
                throw new JsonException("Unexpected character '" + c + "' at index " + Index);
            }

            private object ReadLiteral(string literal, object value)
            {
                if (Index + literal.Length > _s.Length)
                    throw new JsonException("Invalid literal at index " + Index);
                for (int i = 0; i < literal.Length; i++)
                {
                    if (_s[Index + i] != literal[i])
                        throw new JsonException("Invalid literal at index " + Index);
                }
                Index += literal.Length;
                return value;
            }

            private Dictionary<string, object> ReadObject(int depth)
            {
                Index++; // '{'
                Dictionary<string, object> obj = new Dictionary<string, object>(StringComparer.Ordinal);
                SkipWhitespace();
                if (!AtEnd && _s[Index] == '}')
                {
                    Index++;
                    return obj;
                }
                while (true)
                {
                    SkipWhitespace();
                    if (AtEnd || _s[Index] != '"')
                        throw new JsonException("Expected object key string at index " + Index);
                    string key = ReadString();
                    SkipWhitespace();
                    if (AtEnd || _s[Index] != ':')
                        throw new JsonException("Expected ':' at index " + Index);
                    Index++;
                    SkipWhitespace();
                    object val = ReadValue(depth);
                    obj[key] = val;
                    SkipWhitespace();
                    if (AtEnd) throw new JsonException("Unterminated object");
                    if (_s[Index] == '}')
                    {
                        Index++;
                        return obj;
                    }
                    if (_s[Index] != ',')
                        throw new JsonException("Expected ',' or '}' at index " + Index);
                    Index++;
                }
            }

            private List<object> ReadArray(int depth)
            {
                Index++; // '['
                List<object> list = new List<object>();
                SkipWhitespace();
                if (!AtEnd && _s[Index] == ']')
                {
                    Index++;
                    return list;
                }
                while (true)
                {
                    SkipWhitespace();
                    list.Add(ReadValue(depth));
                    SkipWhitespace();
                    if (AtEnd) throw new JsonException("Unterminated array");
                    if (_s[Index] == ']')
                    {
                        Index++;
                        return list;
                    }
                    if (_s[Index] != ',')
                        throw new JsonException("Expected ',' or ']' at index " + Index);
                    Index++;
                }
            }

            private string ReadString()
            {
                Index++; // '"'
                StringBuilder sb = new StringBuilder();
                while (!AtEnd)
                {
                    char c = _s[Index++];
                    if (c == '"') return sb.ToString();
                    if (c < 0x20) throw new JsonException("Unescaped control character in string");
                    if (c == '\\')
                    {
                        if (AtEnd) throw new JsonException("Unterminated escape sequence");
                        char esc = _s[Index++];
                        switch (esc)
                        {
                            case '"': sb.Append('"'); break;
                            case '\\': sb.Append('\\'); break;
                            case '/': sb.Append('/'); break;
                            case 'b': sb.Append('\b'); break;
                            case 'f': sb.Append('\f'); break;
                            case 'n': sb.Append('\n'); break;
                            case 'r': sb.Append('\r'); break;
                            case 't': sb.Append('\t'); break;
                            case 'u':
                                if (Index + 4 > _s.Length) throw new JsonException("Incomplete unicode escape");
                                string hex = _s.Substring(Index, 4);
                                int code;
                                if (!int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out code))
                                    throw new JsonException("Invalid unicode escape");
                                sb.Append((char)code);
                                Index += 4;
                                break;
                            default:
                                throw new JsonException("Invalid escape character '\\" + esc + "'");
                        }
                    }
                    else
                    {
                        sb.Append(c);
                    }
                }
                throw new JsonException("Unterminated string");
            }

            private double ReadNumber()
            {
                int start = Index;
                if (_s[Index] == '-') Index++;
                if (AtEnd) throw new JsonException("Invalid number");
                if (_s[Index] == '0')
                {
                    Index++;
                }
                else if (_s[Index] >= '1' && _s[Index] <= '9')
                {
                    while (!AtEnd && _s[Index] >= '0' && _s[Index] <= '9') Index++;
                }
                else
                {
                    throw new JsonException("Invalid number at index " + Index);
                }

                if (!AtEnd && _s[Index] == '.')
                {
                    Index++;
                    if (AtEnd || _s[Index] < '0' || _s[Index] > '9')
                        throw new JsonException("Invalid fraction in number");
                    while (!AtEnd && _s[Index] >= '0' && _s[Index] <= '9') Index++;
                }

                if (!AtEnd && (_s[Index] == 'e' || _s[Index] == 'E'))
                {
                    Index++;
                    if (!AtEnd && (_s[Index] == '+' || _s[Index] == '-')) Index++;
                    if (AtEnd || _s[Index] < '0' || _s[Index] > '9')
                        throw new JsonException("Invalid exponent in number");
                    while (!AtEnd && _s[Index] >= '0' && _s[Index] <= '9') Index++;
                }

                string raw = _s.Substring(start, Index - start);
                double val;
                if (!double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out val) ||
                    double.IsNaN(val) || double.IsInfinity(val))
                {
                    throw new JsonException("Number out of range: " + raw);
                }
                return val;
            }
        }
    }
}
