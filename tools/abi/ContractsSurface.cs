// Build with the desktop .NET Framework compiler so the reflection context matches net48.
// A separate process inspects one assembly; old and new versions have the same CLR identity.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;

internal static class ContractsSurface
{
    const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Public | BindingFlags.NonPublic |
        BindingFlags.Instance | BindingFlags.Static;

    static string Name(Type t)
    {
        if (t == null) return "-";
        if (t.IsGenericParameter) return (t.DeclaringMethod == null ? "!" : "!!") + t.GenericParameterPosition;
        if (t.IsByRef) return Name(t.GetElementType()) + "&";
        if (t.IsPointer) return Name(t.GetElementType()) + "*";
        if (t.IsArray) return Name(t.GetElementType()) + "[" + new string(',', t.GetArrayRank() - 1) + "]";
        string scope = t.Assembly.GetName().Name;
        string prefix = scope == "mscorlib" || scope == "PEV.Contracts" ? "" : "[" + scope + "]";
        if (!t.IsGenericType) return prefix + t.FullName;
        return prefix + t.GetGenericTypeDefinition().FullName + "<" +
            string.Join(",", t.GetGenericArguments().Select(Name)) + ">";
    }

    static string Types(IEnumerable<Type> list)
    {
        return string.Join(",", list.Select(Name).OrderBy(n => n, StringComparer.Ordinal));
    }

    static string Generic(Type[] args)
    {
        if (args.Length == 0) return "";
        return "<" + string.Join(",", args.Select(a => a.Name + ":" + a.GenericParameterAttributes + ":" +
            Types(a.GetGenericParameterConstraints()))) + ">";
    }

    static string Constant(object value)
    {
        if (value == null) return "null";
        if (value is string) return "\"" + ((string)value).Replace("\\", "\\\\").Replace("\"", "\\\"")
            .Replace("\n", "\\n").Replace("\r", "\\r").Replace("\t", "\\t") + "\"";
        if (value is float) return ((float)value).ToString("R", CultureInfo.InvariantCulture);
        if (value is double) return ((double)value).ToString("R", CultureInfo.InvariantCulture);
        return Convert.ToString(value, CultureInfo.InvariantCulture);
    }

    static string Parameter(ParameterInfo p)
    {
        var required = p.GetRequiredCustomModifiers();
        return (p.IsIn ? "in " : "") + (p.IsOut ? "out " : "") + (p.IsOptional ? "optional " : "") +
            (p.IsDefined(typeof(ParamArrayAttribute), false) ? "params " : "") +
            (required.Length > 0 ? "modreq(" + Types(required) + ") " : "") + Name(p.ParameterType) +
            (p.Position < 0 ? "" : " " + p.Name) +
            (p.Position >= 0 && p.HasDefaultValue ? "=" + Constant(p.RawDefaultValue) : "");
    }

    static bool Exposed(MethodBase m)
    {
        return m != null && (m.IsPublic || m.IsFamily || m.IsFamilyOrAssembly);
    }

    static IEnumerable<string> Surface(Type t)
    {
        string owner = t.FullName + "\t";
        string kind = t.IsInterface ? "interface" : t.IsEnum ? "enum" : t.IsValueType ? "struct" : "class";
        string layout = t.IsExplicitLayout ? " explicit" : t.IsLayoutSequential ? " sequential" : "";
        yield return "T\t" + owner + kind + "\t" + (t.IsNestedPublic ? "nested" : "public") +
            (t.IsAbstract ? " abstract" : "") + (t.IsSealed ? " sealed" : "") + layout +
            Generic(t.GetGenericArguments()) + " base=" + Name(t.BaseType) + " interfaces=" + Types(t.GetInterfaces());
        foreach (var f in t.GetFields(Declared))
        {
            if (!f.IsPublic && !f.IsFamily && !f.IsFamilyOrAssembly) continue;
            yield return "F\t" + owner + f.Attributes + " " + Name(f.FieldType) + " " + f.Name +
                (f.IsLiteral ? "=" + Constant(f.GetRawConstantValue()) : "");
        }
        foreach (var m in t.GetMethods(Declared).Cast<MethodBase>().Concat(t.GetConstructors(Declared)).Where(Exposed))
        {
            var method = m as MethodInfo;
            string result = method == null ? "" : Parameter(method.ReturnParameter) + " ";
            string flags = (m.IsPublic ? "public" : m.IsFamily ? "protected" : "protected internal") +
                (m.IsStatic ? " static" : "") + (m.IsAbstract ? " abstract" : m.IsVirtual ? " virtual" : "") +
                (m.IsFinal ? " final" : "") + ((m.Attributes & MethodAttributes.NewSlot) != 0 ? " newslot" : "");
            yield return "M\t" + owner + flags + " " + result + m.Name +
                (m.IsGenericMethod ? Generic(m.GetGenericArguments()) : "") +
                "(" + string.Join(", ", m.GetParameters().Select(Parameter)) + ")";
        }
        foreach (var p in t.GetProperties(Declared).Where(p => p.GetAccessors(true).Any(Exposed)))
            yield return "P\t" + owner + Name(p.PropertyType) + " " + p.Name +
                (Exposed(p.GetGetMethod(true)) ? " get" : "") + (Exposed(p.GetSetMethod(true)) ? " set" : "");
        foreach (var e in t.GetEvents(Declared).Where(e => Exposed(e.GetAddMethod(true))))
            yield return "E\t" + owner + Name(e.EventHandlerType) + " " + e.Name;
    }

    static void Main(string[] args)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (sender, ev) => {
            foreach (string dir in args[1].Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string file = Path.Combine(dir, new AssemblyName(ev.Name).Name + ".dll");
                if (File.Exists(file)) return Assembly.LoadFrom(file);
            }
            return null;
        };
        var assembly = Assembly.LoadFrom(args[0]);
        var entries = assembly.GetExportedTypes().OrderBy(t => t.FullName, StringComparer.Ordinal)
            .SelectMany(t => Surface(t).OrderByDescending(s => s[0] == 'T').ThenBy(s => s, StringComparer.Ordinal));
        File.WriteAllLines(args[2], new[] { "A\t" + assembly.FullName }.Concat(entries), new UTF8Encoding(false));
    }
}
