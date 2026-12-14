using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using UnityEngine;

namespace LogLudo.Internal
{
    /// <summary>
    /// Zero-dependency RFC-8259 JSON serializer and parser for LogLudo Unity SDK.
    /// Works identically across Mono, IL2CPP, WebGL, iOS, Android, and Desktop with
    /// invariant culture formatting and native Unity vector/color serialization.
    /// </summary>
    internal static class LogLudoJson
    {
        public static string Serialize(object value)
        {
            var sb = new StringBuilder(128);
            WriteValue(sb, value, 0);
            return sb.ToString();
        }

        public static object Deserialize(string json)
        {
            if (string.IsNullOrEmpty(json))
            {
                return null;
            }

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

        private static void WriteValue(StringBuilder sb, object value, int depth)
        {
            if (depth > 32)
            {
                sb.Append("null");
                return;
            }

            if (value == null)
            {
                sb.Append("null");
                return;
            }

            switch (value)
            {
                case string s:
                    WriteString(sb, s);
                    return;
                case char c:
                    WriteString(sb, c.ToString());
                    return;
                case bool b:
                    sb.Append(b ? "true" : "false");
                    return;
                case int i:
                    sb.Append(i.ToString(CultureInfo.InvariantCulture));
                    return;
                case long l:
                    sb.Append(l.ToString(CultureInfo.InvariantCulture));
                    return;
                case uint ui:
                    sb.Append(ui.ToString(CultureInfo.InvariantCulture));
                    return;
                case ulong ul:
                    sb.Append(ul.ToString(CultureInfo.InvariantCulture));
                    return;
                case short sh:
                    sb.Append(sh.ToString(CultureInfo.InvariantCulture));
                    return;
                case byte bt:
                    sb.Append(bt.ToString(CultureInfo.InvariantCulture));
                    return;
                case float f:
                    if (float.IsNaN(f) || float.IsInfinity(f))
                    {
                        sb.Append("0");
                    }
                    else
                    {
                        WriteDouble(sb, f);
                    }
                    return;
                case double d:
                    if (double.IsNaN(d) || double.IsInfinity(d))
                    {
                        sb.Append("0");
                    }
                    else
                    {
                        WriteDouble(sb, d);
                    }
                    return;
                case decimal dec:
                    sb.Append(dec.ToString(CultureInfo.InvariantCulture));
                    return;
                case Enum en:
                    WriteString(sb, en.ToString());
                    return;
                case Vector2 v2:
                    sb.Append("{\"x\":");
                    WriteDouble(sb, Math.Round(v2.x, 2));
                    sb.Append(",\"y\":");
                    WriteDouble(sb, Math.Round(v2.y, 2));
                    sb.Append('}');
                    return;
                case Vector3 v3:
                    sb.Append("{\"x\":");
                    WriteDouble(sb, Math.Round(v3.x, 2));
                    sb.Append(",\"y\":");
                    WriteDouble(sb, Math.Round(v3.y, 2));
                    sb.Append(",\"z\":");
                    WriteDouble(sb, Math.Round(v3.z, 2));
                    sb.Append('}');
                    return;
                case Vector2Int v2i:
                    sb.Append("{\"x\":");
                    sb.Append(v2i.x.ToString(CultureInfo.InvariantCulture));
                    sb.Append(",\"y\":");
                    sb.Append(v2i.y.ToString(CultureInfo.InvariantCulture));
                    sb.Append('}');
                    return;
                case Vector3Int v3i:
                    sb.Append("{\"x\":");
                    sb.Append(v3i.x.ToString(CultureInfo.InvariantCulture));
                    sb.Append(",\"y\":");
                    sb.Append(v3i.y.ToString(CultureInfo.InvariantCulture));
                    sb.Append(",\"z\":");
                    sb.Append(v3i.z.ToString(CultureInfo.InvariantCulture));
                    sb.Append('}');
                    return;
                case Color col:
                    WriteString(sb, "#" + ColorUtility.ToHtmlStringRGBA(col));
                    return;
                case Color32 col32:
                    WriteString(sb, "#" + ColorUtility.ToHtmlStringRGBA(col32));
                    return;
                case Quaternion q:
                    sb.Append("{\"x\":");
                    WriteDouble(sb, Math.Round(q.x, 4));
                    sb.Append(",\"y\":");
                    WriteDouble(sb, Math.Round(q.y, 4));
                    sb.Append(",\"z\":");
                    WriteDouble(sb, Math.Round(q.z, 4));
                    sb.Append(",\"w\":");
                    WriteDouble(sb, Math.Round(q.w, 4));
                    sb.Append('}');
                    return;
                case IDictionary dict:
                    WriteDictionary(sb, dict, depth + 1);
                    return;
                case IEnumerable list:
                    WriteArray(sb, list, depth + 1);
                    return;
                default:
                    WriteString(sb, value.ToString() ?? string.Empty);
                    return;
            }
        }

        private static void WriteDouble(StringBuilder sb, double d)
        {
            if (Math.Abs(d) < 1e-12)
            {
                sb.Append('0');
                return;
            }
            sb.Append(d.ToString("0.###############", CultureInfo.InvariantCulture));
        }

        private static void WriteDictionary(StringBuilder sb, IDictionary dict, int depth)
        {
            sb.Append('{');
            bool first = true;
            foreach (DictionaryEntry entry in dict)
            {
                string key = entry.Key?.ToString() ?? string.Empty;
                if (!first)
                {
                    sb.Append(',');
                }
                first = false;
                WriteString(sb, key);
                sb.Append(':');
                WriteValue(sb, entry.Value, depth);
            }
            sb.Append('}');
        }

        private static void WriteArray(StringBuilder sb, IEnumerable enumerable, int depth)
        {
            sb.Append('[');
            bool first = true;
            foreach (object item in enumerable)
            {
                if (!first)
                {
                    sb.Append(',');
                }
                first = false;
                WriteValue(sb, item, depth);
            }
            sb.Append(']');
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            for (int i = 0; i < s.Length; i++)
            {
                char ch = s[i];
                switch (ch)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\b': sb.Append("\\b"); break;
                    case '\f': sb.Append("\\f"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (ch < ' ')
                        {
                            sb.Append("\\u");
                            sb.Append(((int)ch).ToString("x4", CultureInfo.InvariantCulture));
                        }
                        else
                        {
                            sb.Append(ch);
                        }
                        break;
                }
            }
            sb.Append('"');
        }

        private sealed class Parser
        {
            private readonly string _json;
            private int _pos;

            public Parser(string json)
            {
                _json = json;
            }

            public object ParseValue()
            {
                SkipWhitespace();
                if (_pos >= _json.Length) return null;

                char ch = _json[_pos];
                switch (ch)
                {
                    case '{': return ParseObject();
                    case '[': return ParseArray();
                    case '"': return ParseString();
                    case 't':
                        if (MatchLiteral("true")) return true;
                        return null;
                    case 'f':
                        if (MatchLiteral("false")) return false;
                        return null;
                    case 'n':
                        MatchLiteral("null");
                        return null;
                    default:
                        if (ch == '-' || (ch >= '0' && ch <= '9'))
                        {
                            return ParseNumber();
                        }
                        return null;
                }
            }

            private Dictionary<string, object> ParseObject()
            {
                var dict = new Dictionary<string, object>(StringComparer.Ordinal);
                _pos++; // '{'
                SkipWhitespace();
                if (_pos < _json.Length && _json[_pos] == '}')
                {
                    _pos++;
                    return dict;
                }

                while (_pos < _json.Length)
                {
                    SkipWhitespace();
                    if (_pos >= _json.Length || _json[_pos] != '"') break;
                    string key = ParseString();
                    SkipWhitespace();
                    if (_pos >= _json.Length || _json[_pos] != ':') break;
                    _pos++;
                    object val = ParseValue();
                    dict[key] = val;
                    SkipWhitespace();
                    if (_pos < _json.Length && _json[_pos] == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (_pos < _json.Length && _json[_pos] == '}')
                    {
                        _pos++;
                    }
                    break;
                }
                return dict;
            }

            private List<object> ParseArray()
            {
                var list = new List<object>();
                _pos++; // '['
                SkipWhitespace();
                if (_pos < _json.Length && _json[_pos] == ']')
                {
                    _pos++;
                    return list;
                }

                while (_pos < _json.Length)
                {
                    object val = ParseValue();
                    list.Add(val);
                    SkipWhitespace();
                    if (_pos < _json.Length && _json[_pos] == ',')
                    {
                        _pos++;
                        continue;
                    }
                    if (_pos < _json.Length && _json[_pos] == ']')
                    {
                        _pos++;
                    }
                    break;
                }
                return list;
            }

            private string ParseString()
            {
                _pos++; // '"'
                var sb = new StringBuilder();
                while (_pos < _json.Length)
                {
                    char ch = _json[_pos++];
                    if (ch == '"')
                    {
                        return sb.ToString();
                    }
                    if (ch == '\\' && _pos < _json.Length)
                    {
                        char esc = _json[_pos++];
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
                                if (_pos + 4 <= _json.Length)
                                {
                                    string hex = _json.Substring(_pos, 4);
                                    if (int.TryParse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int code))
                                    {
                                        sb.Append((char)code);
                                    }
                                    _pos += 4;
                                }
                                break;
                            default:
                                sb.Append(esc);
                                break;
                        }
                    }
                    else
                    {
                        sb.Append(ch);
                    }
                }
                return sb.ToString();
            }

            private object ParseNumber()
            {
                int start = _pos;
                bool isFloat = false;
                if (_json[_pos] == '-') _pos++;
                while (_pos < _json.Length)
                {
                    char ch = _json[_pos];
                    if (ch >= '0' && ch <= '9')
                    {
                        _pos++;
                    }
                    else if (ch == '.' || ch == 'e' || ch == 'E' || ch == '+' || ch == '-')
                    {
                        if ((ch == '+' || ch == '-') && _pos > start && _json[_pos - 1] != 'e' && _json[_pos - 1] != 'E')
                        {
                            break;
                        }
                        isFloat = true;
                        _pos++;
                    }
                    else
                    {
                        break;
                    }
                }

                string raw = _json.Substring(start, _pos - start);
                if (!isFloat && long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long lVal))
                {
                    return lVal;
                }
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double dVal))
                {
                    return dVal;
                }
                return 0L;
            }

            private bool MatchLiteral(string literal)
            {
                if (_pos + literal.Length > _json.Length) return false;
                for (int i = 0; i < literal.Length; i++)
                {
                    if (_json[_pos + i] != literal[i]) return false;
                }
                _pos += literal.Length;
                return true;
            }

            private void SkipWhitespace()
            {
                while (_pos < _json.Length && char.IsWhiteSpace(_json[_pos]))
                {
                    _pos++;
                }
            }
        }
    }
}
