using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ShuiHuEdit.Cli
{
    /// <summary>
    /// 极简 JSON 解析/生成（为 <c>--script ops.json</c> 服务）。
    ///
    /// <para>为什么不用现成库：net48 没有 System.Text.Json；引 System.Web.Extensions 的
    /// JavaScriptSerializer 会多一条程序集依赖，违反「依赖只有 OS 自带组件」的约束（C5）。
    /// 本文件只实现脚本需要的子集：object / array / string / number / true / false / null。</para>
    /// </summary>
    public sealed class JsonValue
    {
        public enum Kind { Null, Bool, Number, String, Array, Object }

        public Kind Type { get; private set; }
        private bool _bool;
        private double _number;
        private string _string;
        private List<JsonValue> _array;
        private Dictionary<string, JsonValue> _object;

        public static JsonValue Null() { return new JsonValue { Type = Kind.Null }; }
        public static JsonValue Bool(bool v) { return new JsonValue { Type = Kind.Bool, _bool = v }; }
        public static JsonValue Number(double v) { return new JsonValue { Type = Kind.Number, _number = v }; }
        public static JsonValue Str(string v) { return new JsonValue { Type = Kind.String, _string = v ?? string.Empty }; }
        public static JsonValue Array() { return new JsonValue { Type = Kind.Array, _array = new List<JsonValue>() }; }
        public static JsonValue Object() { return new JsonValue { Type = Kind.Object, _object = new Dictionary<string, JsonValue>(StringComparer.Ordinal) }; }

        public bool AsBool { get { return _bool; } }
        public double AsDouble { get { return _number; } }
        public int AsInt { get { return (int)Math.Round(_number, MidpointRounding.AwayFromZero); } }
        public long AsLong { get { return (long)Math.Round(_number, MidpointRounding.AwayFromZero); } }
        public string AsString { get { return _string; } }
        public List<JsonValue> Items { get { return _array; } }

        public int Count
        {
            get
            {
                if (Type == Kind.Array) return _array.Count;
                if (Type == Kind.Object) return _object.Count;
                return 0;
            }
        }

        public bool Has(string key)
        {
            return Type == Kind.Object && _object.ContainsKey(key);
        }

        public JsonValue Get(string key)
        {
            if (Type != Kind.Object) return null;
            JsonValue v;
            return _object.TryGetValue(key, out v) ? v : null;
        }

        public string GetString(string key, string fallback = null)
        {
            JsonValue v = Get(key);
            return v != null && v.Type == Kind.String ? v._string : fallback;
        }

        public int GetInt(string key, int fallback = 0)
        {
            JsonValue v = Get(key);
            return v != null && v.Type == Kind.Number ? v.AsInt : fallback;
        }

        public JsonValue Add(JsonValue v)
        {
            if (Type != Kind.Array) throw new InvalidOperationException("不是数组");
            _array.Add(v);
            return this;
        }

        public void Set(string key, JsonValue v)
        {
            if (Type != Kind.Object) throw new InvalidOperationException("不是对象");
            _object[key] = v;
        }
    }

    /// <summary>递归下降 JSON 解析器（子集）。解析失败抛 <see cref="FormatException"/>。</summary>
    public sealed class JsonParser
    {
        private readonly string _s;
        private int _i;

        private JsonParser(string text) { _s = text ?? string.Empty; _i = 0; }

        /// <summary>解析整段文本。</summary>
        public static JsonValue Parse(string text)
        {
            var p = new JsonParser(text);
            p.SkipWs();
            JsonValue v = p.ParseValue();
            p.SkipWs();
            if (p._i != p._s.Length) throw new FormatException("JSON 尾部有多余字符 @" + p._i);
            return v;
        }

        private void SkipWs()
        {
            while (_i < _s.Length)
            {
                char c = _s[_i];
                if (c == ' ' || c == '\t' || c == '\r' || c == '\n') { _i++; continue; }
                if (c == '/' && _i + 1 < _s.Length && _s[_i + 1] == '/')   // 容忍 // 注释（手写脚本友好）
                {
                    while (_i < _s.Length && _s[_i] != '\n') _i++;
                    continue;
                }
                if (c == '/' && _i + 1 < _s.Length && _s[_i + 1] == '*')
                {
                    _i += 2;
                    while (_i + 1 < _s.Length && !(_s[_i] == '*' && _s[_i + 1] == '/')) _i++;
                    _i = Math.Min(_s.Length, _i + 2);
                    continue;
                }
                break;
            }
        }

        private JsonValue ParseValue()
        {
            SkipWs();
            if (_i >= _s.Length) throw new FormatException("JSON 意外结束");
            char c = _s[_i];
            switch (c)
            {
                case '{': return ParseObject();
                case '[': return ParseArray();
                case '"': return JsonValue.Str(ParseString());
                case 't': Expect("true"); return JsonValue.Bool(true);
                case 'f': Expect("false"); return JsonValue.Bool(false);
                case 'n': Expect("null"); return JsonValue.Null();
                default:
                    if (c == '-' || (c >= '0' && c <= '9')) return ParseNumber();
                    throw new FormatException("非法 JSON 字符 '" + c + "' @" + _i);
            }
        }

        private void Expect(string lit)
        {
            if (_i + lit.Length > _s.Length || string.CompareOrdinal(_s, _i, lit, 0, lit.Length) != 0)
                throw new FormatException("期望 '" + lit + "' @" + _i);
            _i += lit.Length;
        }

        private JsonValue ParseObject()
        {
            JsonValue o = JsonValue.Object();
            _i++; // {
            SkipWs();
            if (_i < _s.Length && _s[_i] == '}') { _i++; return o; }
            while (true)
            {
                SkipWs();
                string key = ParseString();
                SkipWs();
                if (_i >= _s.Length || _s[_i] != ':') throw new FormatException("对象缺少 ':' @" + _i);
                _i++;
                o.Set(key, ParseValue());
                SkipWs();
                if (_i >= _s.Length) throw new FormatException("对象未闭合");
                if (_s[_i] == ',') { _i++; continue; }
                if (_s[_i] == '}') { _i++; break; }
                throw new FormatException("对象内期望 ',' 或 '}' @" + _i);
            }
            return o;
        }

        private JsonValue ParseArray()
        {
            JsonValue a = JsonValue.Array();
            _i++; // [
            SkipWs();
            if (_i < _s.Length && _s[_i] == ']') { _i++; return a; }
            while (true)
            {
                a.Add(ParseValue());
                SkipWs();
                if (_i >= _s.Length) throw new FormatException("数组未闭合");
                if (_s[_i] == ',') { _i++; continue; }
                if (_s[_i] == ']') { _i++; break; }
                throw new FormatException("数组内期望 ',' 或 ']' @" + _i);
            }
            return a;
        }

        private string ParseString()
        {
            if (_i >= _s.Length || _s[_i] != '"') throw new FormatException("期望字符串 @" + _i);
            _i++;
            var sb = new StringBuilder();
            while (_i < _s.Length)
            {
                char c = _s[_i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (_i >= _s.Length) throw new FormatException("字符串转义未结束");
                char e = _s[_i++];
                switch (e)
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
                        if (_i + 4 > _s.Length) throw new FormatException("\\u 转义不足 4 位");
                        sb.Append((char)int.Parse(_s.Substring(_i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        _i += 4;
                        break;
                    default: throw new FormatException("未知转义 \\" + e);
                }
            }
            throw new FormatException("字符串未闭合");
        }

        private JsonValue ParseNumber()
        {
            int start = _i;
            if (_i < _s.Length && _s[_i] == '-') _i++;
            while (_i < _s.Length && char.IsDigit(_s[_i])) _i++;
            if (_i < _s.Length && _s[_i] == '.')
            {
                _i++;
                while (_i < _s.Length && char.IsDigit(_s[_i])) _i++;
            }
            if (_i < _s.Length && (_s[_i] == 'e' || _s[_i] == 'E'))
            {
                _i++;
                if (_i < _s.Length && (_s[_i] == '+' || _s[_i] == '-')) _i++;
                while (_i < _s.Length && char.IsDigit(_s[_i])) _i++;
            }
            double d = double.Parse(_s.Substring(start, _i - start), CultureInfo.InvariantCulture);
            return JsonValue.Number(d);
        }
    }
}