using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Gp.PublishSdk
{
    /// <summary>
    /// 零外部依赖 RFC-8259 JSON 序列化与反序列化器。
    /// 避免在通用 UPM 包中强依赖 Newtonsoft.Json，并彻底规避 WebGL / IL2CPP AOT 反射裁剪风险。
    /// </summary>
    public static class PublishJson
    {
        public static string Serialize(object obj)
        {
            var sb = new StringBuilder(256);
            WriteValue(sb, obj);
            return sb.ToString();
        }

        public static object Deserialize(string json)
        {
            if (string.IsNullOrWhiteSpace(json)) return null;
            var parser = new Parser(json);
            return parser.ParseValue();
        }

        public static Dictionary<string, object> DeserializeObject(string json)
        {
            return Deserialize(json) as Dictionary<string, object>;
        }

        public static List<object> DeserializeArray(string json)
        {
            return Deserialize(json) as List<object>;
        }

        public static bool IsValidJsonObject(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return false;
            string t = raw.Trim();
            if (t.Length < 2 || t[0] != '{' || t[t.Length - 1] != '}') return false;
            try
            {
                return DeserializeObject(t) != null;
            }
            catch
            {
                return false;
            }
        }

        public static string GetString(Dictionary<string, object> obj, string key, string def = "")
        {
            if (obj == null || !obj.TryGetValue(key, out var val) || val == null) return def;
            return val is string s ? s : Convert.ToString(val, CultureInfo.InvariantCulture) ?? def;
        }

        public static bool GetBool(Dictionary<string, object> obj, string key, bool def = false)
        {
            if (obj == null || !obj.TryGetValue(key, out var val) || val == null) return def;
            if (val is bool b) return b;
            if (val is long l) return l != 0;
            if (val is double d) return Math.Abs(d) > double.Epsilon;
            if (val is string s && bool.TryParse(s, out var pb)) return pb;
            return def;
        }

        public static int GetInt(Dictionary<string, object> obj, string key, int def = 0)
        {
            return (int)GetLong(obj, key, def);
        }

        public static long GetLong(Dictionary<string, object> obj, string key, long def = 0L)
        {
            if (obj == null || !obj.TryGetValue(key, out var val) || val == null) return def;
            if (val is long l) return l;
            if (val is int i) return i;
            if (val is double d) return (long)d;
            if (val is float f) return (long)f;
            if (val is string s && long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pl)) return pl;
            return def;
        }

        public static Dictionary<string, object> GetObject(Dictionary<string, object> obj, string key)
        {
            if (obj == null || !obj.TryGetValue(key, out var val)) return null;
            return val as Dictionary<string, object>;
        }

        public static string[] GetStringArray(Dictionary<string, object> obj, string key)
        {
            if (obj == null || !obj.TryGetValue(key, out var val) || !(val is List<object> list) || list.Count == 0)
                return Array.Empty<string>();
            var arr = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                arr[i] = list[i] != null ? Convert.ToString(list[i], CultureInfo.InvariantCulture) : "";
            }
            return arr;
        }

        private static void WriteValue(StringBuilder sb, object val)
        {
            if (val == null)
            {
                sb.Append("null");
                return;
            }
            if (val is string s)
            {
                WriteString(sb, s);
                return;
            }
            if (val is bool b)
            {
                sb.Append(b ? "true" : "false");
                return;
            }
            if (val is int i)
            {
                sb.Append(i.ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (val is long l)
            {
                sb.Append(l.ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (val is float f)
            {
                sb.Append(float.IsNaN(f) || float.IsInfinity(f) ? "0" : f.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (val is double d)
            {
                sb.Append(double.IsNaN(d) || double.IsInfinity(d) ? "0" : d.ToString("R", CultureInfo.InvariantCulture));
                return;
            }
            if (val is decimal dec)
            {
                sb.Append(dec.ToString(CultureInfo.InvariantCulture));
                return;
            }
            if (val is IDictionary dict)
            {
                sb.Append('{');
                bool first = true;
                foreach (DictionaryEntry entry in dict)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteString(sb, Convert.ToString(entry.Key, CultureInfo.InvariantCulture) ?? "");
                    sb.Append(':');
                    WriteValue(sb, entry.Value);
                }
                sb.Append('}');
                return;
            }
            if (val is IEnumerable list)
            {
                sb.Append('[');
                bool first = true;
                foreach (object item in list)
                {
                    if (!first) sb.Append(',');
                    first = false;
                    WriteValue(sb, item);
                }
                sb.Append(']');
                return;
            }
            WriteString(sb, Convert.ToString(val, CultureInfo.InvariantCulture) ?? "");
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

        private struct Parser
        {
            private readonly string _src;
            private int _pos;

            public Parser(string src)
            {
                _src = src;
                _pos = 0;
            }

            public object ParseValue()
            {
                SkipWs();
                if (_pos >= _src.Length) return null;
                char c = _src[_pos];
                if (c == '{') return ParseObject();
                if (c == '[') return ParseArray();
                if (c == '"') return ParseString();
                if (c == 't') return ConsumeLiteral("true", true);
                if (c == 'f') return ConsumeLiteral("false", false);
                if (c == 'n') return ConsumeLiteral("null", null);
                if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                return null;
            }

            private Dictionary<string, object> ParseObject()
            {
                var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                _pos++; // '{'
                while (true)
                {
                    SkipWs();
                    if (_pos >= _src.Length) return null;
                    if (_src[_pos] == '}') { _pos++; return dict; }
                    if (_src[_pos] != '"') return null;
                    string key = ParseString();
                    if (key == null) return null;
                    SkipWs();
                    if (_pos >= _src.Length || _src[_pos] != ':') return null;
                    _pos++;
                    object val = ParseValue();
                    dict[key] = val;
                    SkipWs();
                    if (_pos >= _src.Length) return null;
                    if (_src[_pos] == ',') { _pos++; continue; }
                    if (_src[_pos] == '}') { _pos++; return dict; }
                    return null;
                }
            }

            private List<object> ParseArray()
            {
                var list = new List<object>();
                _pos++; // '['
                while (true)
                {
                    SkipWs();
                    if (_pos >= _src.Length) return null;
                    if (_src[_pos] == ']') { _pos++; return list; }
                    list.Add(ParseValue());
                    SkipWs();
                    if (_pos >= _src.Length) return null;
                    if (_src[_pos] == ',') { _pos++; continue; }
                    if (_src[_pos] == ']') { _pos++; return list; }
                    return null;
                }
            }

            private string ParseString()
            {
                if (_pos >= _src.Length || _src[_pos] != '"') return null;
                _pos++;
                var sb = new StringBuilder();
                while (_pos < _src.Length)
                {
                    char c = _src[_pos++];
                    if (c == '"') return sb.ToString();
                    if (c != '\\') { sb.Append(c); continue; }
                    if (_pos >= _src.Length) return null;
                    char esc = _src[_pos++];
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
                            if (_pos + 4 > _src.Length) return null;
                            string hex = _src.Substring(_pos, 4);
                            _pos += 4;
                            if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                                sb.Append((char)code);
                            break;
                        default:
                            sb.Append(esc);
                            break;
                    }
                }
                return null;
            }

            private object ParseNumber()
            {
                int start = _pos;
                bool isFloat = false;
                if (_src[_pos] == '-') _pos++;
                while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9') _pos++;
                if (_pos < _src.Length && _src[_pos] == '.')
                {
                    isFloat = true;
                    _pos++;
                    while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9') _pos++;
                }
                if (_pos < _src.Length && (_src[_pos] == 'e' || _src[_pos] == 'E'))
                {
                    isFloat = true;
                    _pos++;
                    if (_pos < _src.Length && (_src[_pos] == '+' || _src[_pos] == '-')) _pos++;
                    while (_pos < _src.Length && _src[_pos] >= '0' && _src[_pos] <= '9') _pos++;
                }
                string token = _src.Substring(start, _pos - start);
                if (!isFloat && long.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l))
                    return l;
                if (double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    return d;
                return 0L;
            }

            private object ConsumeLiteral(string literal, object value)
            {
                if (_pos + literal.Length <= _src.Length &&
                    string.Compare(_src, _pos, literal, 0, literal.Length, StringComparison.Ordinal) == 0)
                {
                    _pos += literal.Length;
                    return value;
                }
                return null;
            }

            private void SkipWs()
            {
                while (_pos < _src.Length)
                {
                    char c = _src[_pos];
                    if (c == ' ' || c == '\t' || c == '\r' || c == '\n') _pos++;
                    else break;
                }
            }
        }
    }
}
