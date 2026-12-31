using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Runtime.CompilerServices;

namespace Engine.Cli;

internal sealed class ApiSignature
{
    private readonly NullabilityInfoContext nullable = new();

    internal static Type? Parent(Type type) => type.BaseType is { } parent &&
        parent != typeof(object) && !type.IsValueType && parent != typeof(MulticastDelegate) ? parent : null;

    internal static string Declaration(Type type)
    {
        string name = TypeName(type);
        if (type.IsEnum) return "public enum " + name;
        if (type.IsInterface) return "public interface " + name;
        if (type.BaseType == typeof(MulticastDelegate)) return "public delegate " + name;
        bool record = type.GetMethod("PrintMembers", BindingFlags.Instance | BindingFlags.NonPublic,
            [typeof(System.Text.StringBuilder)])?.IsDefined(typeof(CompilerGeneratedAttribute)) == true;
        string kind = record ? "record " : "";
        if (type.IsValueType)
            return "public " + (type.IsDefined(typeof(IsReadOnlyAttribute)) ? "readonly " : "") + kind + "struct " + name;
        string modifier = type.IsAbstract ? type.IsSealed ? "static " : "abstract " : type.IsSealed ? "sealed " : "";
        string parent = Parent(type) is { } basis ? " : " + TypeName(basis) : "";
        return "public " + modifier + kind + "class " + name + parent;
    }

    private static string Access(MethodBase method)
    {
        string access = method.IsPublic ? "" : "protected ";
        if (method.IsStatic) return access + "static ";
        if (method.IsAbstract) return access + "abstract ";
        if (method is MethodInfo { IsVirtual: true } info)
        {
            if (info.GetBaseDefinition().DeclaringType != info.DeclaringType)
                return access + (info.IsFinal ? "sealed override " : "override ");
            if (!info.IsFinal) return access + "virtual ";
        }
        return access;
    }

    private static string Required(MemberInfo member) =>
        member.IsDefined(typeof(RequiredMemberAttribute)) ? "required " : "";

    private static string Accessor(MethodInfo? method, bool publicProperty, string keyword)
    {
        if (method == null || !(method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly)) return "";
        return (publicProperty && !method.IsPublic ? "protected " : "") + keyword + "; ";
    }

    internal static string TypeName(Type type, NullabilityInfo? info = null)
    {
        if (type.IsByRef) return TypeName(type.GetElementType()!, info);
        if (Nullable.GetUnderlyingType(type) is { } element) return TypeName(element, info) + "?";
        string suffix = !type.IsValueType && info?.ReadState == NullabilityState.Nullable ? "?" : "";
        if (type.IsArray)
            return TypeName(type.GetElementType()!, info?.ElementType) + "[" + new string(',', type.GetArrayRank() - 1) + "]" + suffix;
        if (type.IsGenericParameter) return type.Name;
        var args = type.GetGenericArguments();
        int outer = type.DeclaringType?.GetGenericArguments().Length ?? 0;
        string prefix = type.DeclaringType == null ? "" : TypeName(type.DeclaringType) + ".";
        string name = type.FullName switch
        {
            "System.Void" => "void", "System.Boolean" => "bool", "System.Char" => "char",
            "System.Byte" => "byte", "System.SByte" => "sbyte", "System.Int16" => "short",
            "System.UInt16" => "ushort", "System.Int32" => "int", "System.UInt32" => "uint",
            "System.Int64" => "long", "System.UInt64" => "ulong", "System.Single" => "float",
            "System.Double" => "double", "System.Decimal" => "decimal", "System.Object" => "object",
            "System.String" => "string", _ => type.Name.Split('`')[0]
        };
        if (args.Length > outer)
            name += "<" + string.Join(", ", args.Select((arg, i) =>
                TypeName(arg, info?.GenericTypeArguments.ElementAtOrDefault(i))).Skip(outer)) + ">";
        return prefix + name + suffix;
    }

    private static string Literal(object? value, Type type)
    {
        if (value == null) return type.IsValueType && Nullable.GetUnderlyingType(type) == null ? "default" : "null";
        if (value is bool b) return b ? "true" : "false";
        if (value is string s) return JsonSerializer.Serialize(s);
        if (value is char c) return "'" + JsonSerializer.Serialize(c)[1..^1] + "'";
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsEnum) return Enum.GetName(type, value) is { } name ? TypeName(type) + "." + name :
            $"({TypeName(type)}){Convert.ToInt64(value, CultureInfo.InvariantCulture)}";
        string text = Convert.ToString(value, CultureInfo.InvariantCulture)!;
        if (value is float f)
            return !float.IsFinite(f) ? "float." + (float.IsNaN(f) ? "NaN" : f < 0 ? "NegativeInfinity" : "PositiveInfinity")
                : text + "f";
        if (value is double d && !double.IsFinite(d))
            return "double." + (double.IsNaN(d) ? "NaN" : d < 0 ? "NegativeInfinity" : "PositiveInfinity");
        return text + (value is decimal ? "m" : "");
    }

    private string ParameterType(ParameterInfo p)
    {
        var type = p.ParameterType.IsByRef ? p.ParameterType.GetElementType()! : p.ParameterType;
        if (!type.IsGenericParameter) return TypeName(type, nullable.Create(p));
        // NullabilityInfo also reports Nullable for an unconstrained T. Use the annotation
        // at this use site, not the constraint on the type parameter, to distinguish T?.
        var annotation = p.GetCustomAttribute<NullableAttribute>()?.NullableFlags.FirstOrDefault()
            ?? p.Member.GetCustomAttribute<NullableContextAttribute>()?.Flag
            ?? p.Member.DeclaringType?.GetCustomAttribute<NullableContextAttribute>()?.Flag;
        return type.Name + (annotation == 2 ? "?" : "");
    }

    private string Parameter(ParameterInfo p)
    {
        string modifier = p.ParameterType.IsByRef ? p.IsOut ? "out " : p.IsIn ? "in " : "ref " :
            p.IsDefined(typeof(ParamArrayAttribute)) ? "params " : "";
        if (p.Position == 0 && p.Member.IsDefined(typeof(ExtensionAttribute))) modifier = "this " + modifier;
        string fallback = p.HasDefaultValue ? " = " + Literal(p.DefaultValue, p.ParameterType) : "";
        return modifier + ParameterType(p) + " " + p.Name + fallback;
    }

    private string Parameters(ParameterInfo[] args) => string.Join(", ", args.Select(Parameter));

    internal string Format(MemberInfo member)
    {
        switch (member)
        {
            case ConstructorInfo c:
                return Access(c) + $"{TypeName(c.DeclaringType!)}({Parameters(c.GetParameters())})";
            case MethodInfo m:
                string generic = m.IsGenericMethod
                    ? "<" + string.Join(", ", m.GetGenericArguments().Select(t => t.Name)) + ">" : "";
                return Access(m) + (m.ReturnType.IsByRef ? "ref " : "") +
                    ParameterType(m.ReturnParameter) + $" {m.Name}{generic}({Parameters(m.GetParameters())})";
            case PropertyInfo p:
                var args = p.GetIndexParameters();
                string name = args.Length == 0 ? p.Name : $"this[{Parameters(args)}]";
                MethodInfo accessor = p.GetAccessors(true).FirstOrDefault(m => m.IsPublic) ??
                    p.GetAccessors(true).First(m => m.IsFamily || m.IsFamilyOrAssembly);
                string get = Accessor(p.GetMethod, accessor.IsPublic, "get");
                bool init = p.SetMethod?.ReturnParameter.GetRequiredCustomModifiers().Contains(typeof(IsExternalInit)) == true;
                string set = Accessor(p.SetMethod, accessor.IsPublic, init ? "init" : "set");
                return Access(accessor) + Required(p) +
                    TypeName(p.PropertyType, nullable.Create(p)) + $" {name} {{ {get}{set}}}";
            case FieldInfo f when f.DeclaringType!.IsEnum:
                return f.Name + " = " + Convert.ToString(f.GetRawConstantValue(), CultureInfo.InvariantCulture);
            case FieldInfo f:
                return (f.IsPublic ? "" : "protected ") + Required(f) + (f.IsLiteral ? "const " : f.IsStatic ? "static " : "") + (f.IsInitOnly ? "readonly " : "") +
                    TypeName(f.FieldType, nullable.Create(f)) + " " + f.Name +
                    (f.IsLiteral ? " = " + Literal(f.GetRawConstantValue(), f.FieldType) : "");
            case EventInfo e:
                return Access(e.AddMethod!) + "event " + TypeName(e.EventHandlerType!, nullable.Create(e)) + " " + e.Name;
            default:
                throw new ArgumentException("Unsupported member.");
        }
    }
}
