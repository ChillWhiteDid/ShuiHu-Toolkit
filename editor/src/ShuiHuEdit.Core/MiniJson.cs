using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace ShuiHuEdit.Core
{
    /// <summary>
    /// 核心层用的极简 JSON 子集解析器（object / array / string / number / true / false / null）。
    /// 不引入额外程序集；用于读取扩展特效素材包里的 manifest.json。
    /// </summary>
    internal sealed class MiniJsonValue
    {
        public enum Kind { Null, Bool, Number, String, Array, Object }

        public Kind Type { get; private set; }
        public bool AsBool { get; private set; }
        public double AsDouble { get; private set; }
        public string AsString { get; private set; }
        public List<MiniJsonValue> Items { get; private set; }
        private Dictionary<string, MiniJsonValue> _object;

        public static MiniJsonValue Null() { return new MiniJsonValue { Type = Kind.Null }; }
        public static MiniJsonValue Bool(bool v) { return new MiniJsonValue { Type = Kind.Bool, AsBool = v }; }
        public static MiniJsonValue Number(double v) { return new MiniJsonValue { Type = Kind.Number, AsDouble = v }; }
        public static MiniJsonValue Str(string v) { return new MiniJsonValue { Type = Kind.String, AsString = v ?? string.Empty }; }
        public static MiniJsonValue Array() { return new MiniJsonValue { Type = Kind.Array, Items = new List<MiniJsonValue>() }; }
        public static MiniJsonValue Object() { return new MiniJsonValue { Type = Kind.Object, _object = new Dictionary<string, MiniJsonValue>(StringComparer.Ordinal) }; }

        public int AsInt { get { return (int)Math.Round(AsDouble, MidpointRounding.AwayFromZero); } }

        public bool Has(string key)
        {
            return Type == Kind.Object && _object.ContainsKey(key);
        }

        public MiniJsonValue Get(string key)
        {
            if (Type != Kind.Object) return null;
            MiniJsonValue value;
            return _object.TryGetValue(key, out value) ? value : null;
        }

        public string GetString(string key, string fallback = null)
        {
            MiniJsonValue v = Get(key);
            return v != null && v.Type == Kind.String ? v.AsString : fallback;
        }

        public int GetInt(string key, int fallback = 0)
        {
            MiniJsonValue v = Get(key);
            return v != null && v.Type == Kind.Number ? v.AsInt : fallback;
        }

        public void Set(string key, MiniJsonValue v)
        {
            if (Type != Kind.Object) throw new InvalidOperationException("不是 JSON 对象");
            _object[key] = v;
        }
    }

    internal sealed class MiniJsonParser
    {
        private readonly string _s;
        private int _i;

        private MiniJsonParser(string text) { _s = text ?? string.Empty; }

        public static MiniJsonValue Parse(string text)
        {
            var p = new MiniJsonParser(text);
            p.SkipWs();
            MiniJsonValue v = p.ParseValue();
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
                if (c == '/' && _i + 1 < _s.Length && _s[_i + 1] == '/')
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

        private MiniJsonValue ParseValue()
        {
            SkipWs();
            if (_i >= _s.Length) throw new FormatException("JSON 意外结束");
            char c = _s[_i];
            switch (c)
            {
                case '{': return ParseObject();
                case '[': return ParseArray();
                case '"': return MiniJsonValue.Str(ParseString());
                case 't': Expect("true"); return MiniJsonValue.Bool(true);
                case 'f': Expect("false"); return MiniJsonValue.Bool(false);
                case 'n': Expect("null"); return MiniJsonValue.Null();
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

        private MiniJsonValue ParseObject()
        {
            MiniJsonValue o = MiniJsonValue.Object();
            _i++;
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

        private MiniJsonValue ParseArray()
        {
            MiniJsonValue a = MiniJsonValue.Array();
            _i++;
            SkipWs();
            if (_i < _s.Length && _s[_i] == ']') { _i++; return a; }
            while (true)
            {
                a.Items.Add(ParseValue());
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
                        sb.Append((char)int.Parse(_s.Substring(_i, 4),
                            NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        _i += 4;
                        break;
                    default: throw new FormatException("未知转义 \\" + e);
                }
            }
            throw new FormatException("字符串未闭合");
        }

        private MiniJsonValue ParseNumber()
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
            return MiniJsonValue.Number(d);
        }
    }
}
