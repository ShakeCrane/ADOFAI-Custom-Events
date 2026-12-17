using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using ADOFAI;
using Newtonsoft.Json.Linq;

namespace PEV.Storage
{
    /// <summary>
    /// Coerces loosely-typed manifest/script/editor parameter values into concrete ADOFAI PropertyTypes
    /// while strictly rejecting non-finite floating-point values (NaN/Infinity) before LevelEvent.Encode
    /// can ever throw OverflowException.
    /// </summary>
    public static class ParamCoercion
    {
        public static bool TryCoerce(PropertyInfo info, object value, out object coerced, out string error)
        {
            coerced = null;
            error = null;
            if (info == null)
            {
                if (IsNonFiniteNumber(value))
                {
                    error = "floating-point value must be finite";
                    return false;
                }
                coerced = value;
                return true;
            }
            if (value == null)
            {
                coerced = info.value_default;
                return true;
            }
            try
            {
                switch (info.type)
                {
                    case PropertyType.Float:
                    case PropertyType.Rating:
                    {
                        float f = ConvertToFiniteSingle(value);
                        coerced = f;
                        return true;
                    }
                    case PropertyType.Int:
                    {
                        double d = ConvertToFiniteDouble(value);
                        if (d < int.MinValue || d > int.MaxValue)
                        {
                            error = $"integer value {d} out of range";
                            return false;
                        }
                        coerced = Convert.ToInt32(d, CultureInfo.InvariantCulture);
                        return true;
                    }
                    case PropertyType.Bool:
                        coerced = ToBool(value);
                        return true;
                    case PropertyType.String:
                    case PropertyType.LongString:
                    case PropertyType.Color:
                    case PropertyType.File:
                        coerced = value.ToString();
                        return true;
                    case PropertyType.Enum:
                        return TryToEnum(info.enumType, value, out coerced, out error);
                    case PropertyType.Tile:
                        coerced = ToTile(value);
                        return true;
                    case PropertyType.Vector2:
                        coerced = ToVector2(value);
                        return true;
                    case PropertyType.FloatPair:
                        coerced = ToFloatPair(value);
                        return true;
                    default:
                        if (IsNonFiniteNumber(value))
                        {
                            error = "floating-point value must be finite";
                            return false;
                        }
                        coerced = value;
                        return true;
                }
            }
            catch (Exception e)
            {
                error = e.Message;
                return false;
            }
        }

        public static object Coerce(PropertyInfo info, object value)
        {
            if (TryCoerce(info, value, out var result, out _)) return result;
            if (info != null)
            {
                if (info.value_default != null && !IsNonFiniteNumber(info.value_default))
                    return info.value_default;
                switch (info.type)
                {
                    case PropertyType.Float:
                    case PropertyType.Rating: return 0f;
                    case PropertyType.Int: return 0;
                    case PropertyType.Bool: return false;
                    case PropertyType.Vector2: return UnityEngine.Vector2.zero;
                    case PropertyType.FloatPair: return new Tuple<float, float>(0f, 0f);
                    case PropertyType.Tile: return new Tuple<int, TileRelativeTo>(0, TileRelativeTo.ThisTile);
                }
            }
            return info?.value_default;
        }

        internal static bool IsNonFiniteNumber(object value)
        {
            if (value is float f) return float.IsNaN(f) || float.IsInfinity(f);
            if (value is double d) return double.IsNaN(d) || double.IsInfinity(d);
            if (value is UnityEngine.Vector2 v2) return !IsFinite(v2.x) || !IsFinite(v2.y);
            if (value is Tuple<float, float> fp) return !IsFinite(fp.Item1) || !IsFinite(fp.Item2);
            return false;
        }

        private static bool IsFinite(float f) => !float.IsNaN(f) && !float.IsInfinity(f);

        private static double ConvertToFiniteDouble(object value)
        {
            double d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (double.IsNaN(d) || double.IsInfinity(d))
                throw new ArgumentException("floating-point value must be finite");
            return d;
        }

        private static float ConvertToFiniteSingle(object value)
        {
            double d = ConvertToFiniteDouble(value);
            if (d < -3.4e38 || d > 3.4e38)
                throw new ArgumentException("float value out of range");
            float f = (float)d;
            if (float.IsNaN(f) || float.IsInfinity(f))
                throw new ArgumentException("floating-point value must be finite");
            return f;
        }

        private static bool ToBool(object value)
        {
            if (value is bool b) return b;
            string s = value.ToString();
            if (bool.TryParse(s, out bool parsed)) return parsed;
            if (s.Equals("Enabled", StringComparison.OrdinalIgnoreCase)) return true;
            if (s.Equals("Disabled", StringComparison.OrdinalIgnoreCase)) return false;
            throw new ArgumentException($"invalid boolean '{s}'");
        }

        private static bool TryToEnum(Type enumType, object value, out object result, out string error)
        {
            result = null;
            error = null;
            if (enumType == null) { result = value; return true; }
            if (value.GetType() == enumType) { result = value; return true; }
            if (value is int i)
            {
                object boxed = Convert.ChangeType(i, Enum.GetUnderlyingType(enumType), CultureInfo.InvariantCulture);
                if (Enum.IsDefined(enumType, boxed)) { result = Enum.ToObject(enumType, i); return true; }
                error = $"enum value {i} is not defined for {enumType.Name}";
                return false;
            }
            string s = value.ToString();
            if (!string.IsNullOrEmpty(s))
            {
                foreach (string name in Enum.GetNames(enumType))
                {
                    if (string.Equals(name, s, StringComparison.OrdinalIgnoreCase))
                    {
                        result = Enum.Parse(enumType, name, false);
                        return true;
                    }
                }
            }
            if (value is IConvertible && !(value is string))
            {
                int numeric = Convert.ToInt32(value, CultureInfo.InvariantCulture);
                object boxed = Convert.ChangeType(numeric, Enum.GetUnderlyingType(enumType), CultureInfo.InvariantCulture);
                if (Enum.IsDefined(enumType, boxed))
                {
                    result = Enum.ToObject(enumType, numeric);
                    return true;
                }
            }
            error = $"invalid enum value '{s}' for {enumType.Name}";
            return false;
        }

        private static List<object> CollectSequence(object value)
        {
            if (value is JArray arr)
            {
                var list = new List<object>(arr.Count);
                foreach (var item in arr) list.Add(EventInstanceData.Unwrap(item));
                return list;
            }
            if (value is IEnumerable seq && !(value is string) && !(value is IDictionary))
            {
                var list = new List<object>();
                foreach (var item in seq) list.Add(item);
                return list;
            }
            return null;
        }

        private static object ToTile(object value)
        {
            if (value is Tuple<int, TileRelativeTo> tup) return tup;
            var parts = CollectSequence(value);
            if (parts == null || parts.Count == 0)
                throw new ArgumentException("tile value must be [offset, relativeTo]");
            int floor = Convert.ToInt32(ConvertToFiniteDouble(parts[0]), CultureInfo.InvariantCulture);
            string rel = parts.Count >= 2 ? parts[1]?.ToString() : "ThisTile";
            if (!Enum.TryParse(rel, true, out TileRelativeTo r))
                throw new ArgumentException($"invalid TileRelativeTo '{rel}'");
            return new Tuple<int, TileRelativeTo>(floor, r);
        }

        private static object ToVector2(object value)
        {
            if (value is UnityEngine.Vector2 v)
            {
                if (!IsFinite(v.x) || !IsFinite(v.y)) throw new ArgumentException("Vector2 components must be finite");
                return v;
            }
            if (value is Tuple<float, float> pair)
            {
                if (!IsFinite(pair.Item1) || !IsFinite(pair.Item2)) throw new ArgumentException("Vector2 components must be finite");
                return new UnityEngine.Vector2(pair.Item1, pair.Item2);
            }
            var parts = CollectSequence(value);
            if (parts == null || parts.Count < 2)
                throw new ArgumentException("Vector2 value must have at least 2 numeric components");
            float x = ConvertToFiniteSingle(parts[0]);
            float y = ConvertToFiniteSingle(parts[1]);
            return new UnityEngine.Vector2(x, y);
        }

        private static object ToFloatPair(object value)
        {
            if (value is Tuple<float, float> tup)
            {
                if (!IsFinite(tup.Item1) || !IsFinite(tup.Item2)) throw new ArgumentException("FloatPair components must be finite");
                return tup;
            }
            if (value is UnityEngine.Vector2 vec)
            {
                if (!IsFinite(vec.x) || !IsFinite(vec.y)) throw new ArgumentException("FloatPair components must be finite");
                return new Tuple<float, float>(vec.x, vec.y);
            }
            var parts = CollectSequence(value);
            if (parts == null || parts.Count < 2)
                throw new ArgumentException("FloatPair value must have at least 2 numeric components");
            float x = ConvertToFiniteSingle(parts[0]);
            float y = ConvertToFiniteSingle(parts[1]);
            return new Tuple<float, float>(x, y);
        }
    }
}
