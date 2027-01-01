using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using PEV.Model;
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
            return TryCoerce(info.type, info.enumType, value, out coerced, out error);
        }

        internal static bool TryParameter(ParamSpec spec, PropertyInfo info, object value, out object coerced, out string error)
        {
            coerced = null;
            if (info == null || spec == null) { error = "missing parameter metadata"; return false; }
            if (value is JValue scalar) value = scalar.Value;
            if (value is JObject) { error = "object is not a parameter value"; return false; }
            PropertyType type = info.type;
            if (string.Equals(spec.Type, "Choice", StringComparison.OrdinalIgnoreCase))
            {
                if (info.type != PropertyType.Enum || info.enumType == null || !info.enumType.IsEnum)
                {
                    error = "Choice metadata is not a host enum";
                    return false;
                }
                if (spec.Options == null || !spec.Options.Exists(x => string.Equals(x, value?.ToString(), StringComparison.OrdinalIgnoreCase)))
                {
                    error = "unknown choice";
                    return false;
                }
            }
            else if (spec.Type != null && spec.Type.StartsWith("Enum:", StringComparison.Ordinal))
            {
                if (info.type != PropertyType.Enum || info.enumType == null || !info.enumType.IsEnum)
                { error = "declared Enum cannot be written to host type " + info.type; return false; }
                string declaredName = spec.Type.Substring(5).Trim();
                if (spec.ResolvedType != null && spec.ResolvedType.StartsWith("Enum:", StringComparison.Ordinal))
                    declaredName = spec.ResolvedType.Substring(5).Trim();
                if (!EnumNameMatches(info.enumType, declaredName))
                {
                    error = $"declared enum {declaredName} is incompatible with host enum {info.enumType.FullName}";
                    return false;
                }
            }
            else if (!TryMapDeclared(spec.Type, out PropertyType declared) || !TypesCompatible(declared, info.type))
            {
                error = $"declared type {spec.Type} is incompatible with host type {info.type}";
                return false;
            }
            // The host PropertyInfo is authoritative. For native passthrough fields this is
            // the game's real field type; for injected fields it equals the declaration.
            type = info.type;
            if (!TryCoerce(type, info.enumType, value, out coerced, out error)) return false;
            if (coerced is float f && type == PropertyType.Float && info.encode)
            {
                // LevelEvent.Encode writes Float through Decimal, whose range is smaller than Single.
                try { Convert.ToDecimal(f); }
                catch (OverflowException) { error = "float is outside the host encoder range"; return false; }
            }
            return true;
        }

        /// <summary>
        /// True when a manifest declaration may safely write into a PropertyInfo of the given
        /// native type. Color is text-backed in manifests (legacy AddDecoration color:String),
        /// but a MinMaxGradient field is never fed a string.
        /// </summary>
        internal static bool IsNativeTypeCompatible(ParamSpec spec, PropertyInfo native)
        {
            if (spec == null || native == null) return false;
            if (string.Equals(spec.Type, "Choice", StringComparison.OrdinalIgnoreCase)) return false;
            if (spec.Type != null && spec.Type.StartsWith("Enum:", StringComparison.Ordinal))
            {
                // A dynamically generated fallback enum (ResolvedType set from OptionLabels)
                // never aliases the game's native enum even if an old field shared its name.
                if (spec.ResolvedType != null && spec.ResolvedType.StartsWith("Enum:", StringComparison.Ordinal)) return false;
                return native.type == PropertyType.Enum &&
                       EnumNameMatches(native.enumType, spec.Type.Substring(5).Trim());
            }
            if (!TryMapDeclared(spec.Type, out PropertyType declared)) return false;
            return TypesCompatible(declared, native.type);
        }

        internal static bool TypesCompatible(PropertyType declared, PropertyType native)
        {
            if (!IsStrictlySupported(declared)) return false;
            if (declared == native) return true;
            // Hex strings are the manifest representation of Color fields (legacy too).
            return native == PropertyType.Color &&
                   (declared == PropertyType.String || declared == PropertyType.LongString);
        }

        private static bool TryMapDeclared(string type, out PropertyType declared)
        {
            // Exact documented manifest names only. Do not use Enum.TryParse here: it would
            // accept "Enum", numeric strings or arbitrary case for direct ParamSpec callers.
            switch (type)
            {
                case "Float": declared = PropertyType.Float; return true;
                case "Int": declared = PropertyType.Int; return true;
                case "Rating": declared = PropertyType.Rating; return true;
                case "Bool": declared = PropertyType.Bool; return true;
                case "String": declared = PropertyType.String; return true;
                case "LongString":
                case "Text": declared = PropertyType.LongString; return true;
                case "Color": declared = PropertyType.Color; return true;
                case "File": declared = PropertyType.File; return true;
                case "Tile": declared = PropertyType.Tile; return true;
                case "Vector2": declared = PropertyType.Vector2; return true;
                case "FloatPair": declared = PropertyType.FloatPair; return true;
                case "Note": declared = PropertyType.Note; return true;
                default: declared = PropertyType.NotAssigned; return false;
            }
        }

        private static bool IsStrictlySupported(PropertyType type)
        {
            switch (type)
            {
                case PropertyType.Float:
                case PropertyType.Int:
                case PropertyType.Rating:
                case PropertyType.Bool:
                case PropertyType.String:
                case PropertyType.LongString:
                case PropertyType.Color:
                case PropertyType.File:
                case PropertyType.Enum:
                case PropertyType.Tile:
                case PropertyType.Vector2:
                case PropertyType.FloatPair:
                case PropertyType.Note:
                    return true;
                default:
                    return false;
            }
        }

        private static bool EnumNameMatches(Type enumType, string declared)
        {
            if (enumType == null || !enumType.IsEnum || string.IsNullOrWhiteSpace(declared)) return false;
            string name = declared.Trim();
            int comma = name.IndexOf(',');
            string typePart = (comma >= 0 ? name.Substring(0, comma) : name).Trim();
            string assemblyPart = comma >= 0 ? name.Substring(comma + 1).Split(',')[0].Trim() : null;
            if (!string.IsNullOrEmpty(assemblyPart) &&
                !string.Equals(assemblyPart, enumType.Assembly.GetName().Name, StringComparison.OrdinalIgnoreCase))
                return false;
            // Same aliases as ADOFAI.PropertyInfo's Enum: parser.
            if (typePart == "Ease") return enumType.Name == "Ease";
            if (typePart == "ParticleArcMode") return enumType.Name == "ParticleSystemShapeMultiModeValue";
            return string.Equals(typePart, enumType.Name, StringComparison.Ordinal) ||
                   string.Equals(typePart, enumType.FullName, StringComparison.Ordinal) ||
                   string.Equals(name, enumType.AssemblyQualifiedName, StringComparison.Ordinal);
        }

        private static bool TryCoerce(PropertyType type, Type enumType, object value, out object coerced, out string error)
        {
            coerced = null;
            error = null;
            if (value == null)
            {
                error = "null is not a parameter value";
                return false;
            }
            try
            {
                switch (type)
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
                        coerced = ExactInt(value);
                        return true;
                    }
                    case PropertyType.Bool:
                        coerced = ToBool(value);
                        return true;
                    case PropertyType.String:
                    case PropertyType.LongString:
                    case PropertyType.Color:
                    case PropertyType.File:
                        if (!(value is string)) throw new ArgumentException("expected a string");
                        coerced = value;
                        return true;
                    case PropertyType.Enum:
                        return TryToEnum(enumType, value, out coerced, out error);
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

        private static int ExactInt(object value)
        {
            if (value is string text)
                return int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
            if (value is decimal dec && decimal.Truncate(dec) != dec)
                throw new ArgumentException("expected an exact integer");
            double d = ConvertToFiniteDouble(value);
            if (Math.Truncate(d) != d || d < int.MinValue || d > int.MaxValue)
                throw new ArgumentException("expected an exact Int32");
            return (int)d;
        }

        private static double ConvertToFiniteDouble(object value)
        {
            if (value == null || value is bool || value is char || value is Enum)
                throw new ArgumentException("expected a number");
            if (value is string text)
                value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            double d = Convert.ToDouble(value, CultureInfo.InvariantCulture);
            if (double.IsNaN(d) || double.IsInfinity(d))
                throw new ArgumentException("floating-point value must be finite");
            return d;
        }

        private static float ConvertToFiniteSingle(object value)
        {
            double d = ConvertToFiniteDouble(value);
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
            if (enumType == null || !enumType.IsEnum) { error = "missing enum metadata"; return false; }
            if (value.GetType() == enumType && Enum.IsDefined(enumType, value)) { result = value; return true; }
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
                int numeric = ExactInt(value);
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
            if (value is Tuple<int, TileRelativeTo> tup && Enum.IsDefined(typeof(TileRelativeTo), tup.Item2)) return tup;
            var parts = CollectSequence(value);
            if (parts == null || parts.Count != 2)
                throw new ArgumentException("tile value must be [offset, relativeTo]");
            int floor = ExactInt(parts[0]);
            string rel = parts[1]?.ToString();
            if (!Enum.TryParse(rel, true, out TileRelativeTo r) || !Enum.IsDefined(typeof(TileRelativeTo), r) ||
                !string.Equals(r.ToString(), rel, StringComparison.OrdinalIgnoreCase))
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
            if (parts == null || parts.Count != 2)
                throw new ArgumentException("Vector2 value must have exactly 2 numeric components");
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
            if (parts == null || parts.Count != 2)
                throw new ArgumentException("FloatPair value must have exactly 2 numeric components");
            float x = ConvertToFiniteSingle(parts[0]);
            float y = ConvertToFiniteSingle(parts[1]);
            return new Tuple<float, float>(x, y);
        }
    }
}
