using System.Collections.Concurrent;
using System.Reflection;
using System.Reflection.Emit;
using NSubstitute;
using Vintagestory.API.Common;

namespace ArcanumLib.Tests.Unit;

/// <summary>
/// Creates NSubstitute substitutes for player interfaces (<see cref="IPlayer"/>, <c>IServerPlayer</c>, ...).
/// </summary>
/// <remarks>
/// <para>
/// <see cref="IPlayer"/> declares an <c>internal</c> abstract member (<c>IsInInteractionRangeOf(BlockPos, float)</c>),
/// so neither Castle DynamicProxy nor <see cref="DispatchProxy"/> can implement the interface: the generated
/// type fails to load. VintagestoryAPI grants its internals to an assembly named <c>VSTests</c>.
/// </para>
/// <para>
/// This helper emits, into a dynamic assembly with that name, a public class that implements the requested
/// interface with public virtual members (plus a private implementation of the internal member). NSubstitute
/// then substitutes that class, so <c>Returns</c>, <c>Received</c>, argument matchers, property and event
/// behaviour work exactly as with <c>Substitute.For&lt;IServerPlayer&gt;()</c>.
/// </para>
/// </remarks>
public static class PlayerSubstitute
{
    private static readonly ModuleBuilder Module = AssemblyBuilder
        .DefineDynamicAssembly(new AssemblyName("VSTests"), AssemblyBuilderAccess.Run)
        .DefineDynamicModule("VSTests");

    private static readonly ConcurrentDictionary<Type, Type> Implementations = new();
    private static readonly object EmitLock = new();

    /// <summary>Creates a substitute for the player interface <typeparamref name="T"/>.</summary>
    public static T For<T>() where T : class, IPlayer
    {
        return (T)Substitute.For(new[] { ImplementationOf(typeof(T)) }, Array.Empty<object>());
    }

    private static Type ImplementationOf(Type iface)
    {
        if (Implementations.TryGetValue(iface, out var existing)) return existing;
        lock (EmitLock)
        {
            return Implementations.GetOrAdd(iface, Emit);
        }
    }

    private static Type Emit(Type iface)
    {
        var type = Module.DefineType(
            "SubstitutablePlayer_" + iface.FullName!.Replace('.', '_'),
            TypeAttributes.Public | TypeAttributes.Class,
            typeof(object),
            new[] { iface });
        type.DefineDefaultConstructor(MethodAttributes.Public);

        var interfaces = new[] { iface }.Concat(iface.GetInterfaces()).ToArray();
        var emitted = new Dictionary<MethodInfo, MethodBuilder>();
        var publicNames = new HashSet<string>();

        foreach (var declaring in interfaces)
        {
            foreach (var method in declaring.GetMethods(
                         BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (!method.IsAbstract) continue;
                var signature = method.Name + "(" + string.Join(",", method.GetParameters().Select(p => p.ParameterType.FullName ?? p.ParameterType.Name)) + ")";
                bool asPublic = method.IsPublic && publicNames.Add(signature);
                emitted[method] = EmitMethod(type, method, asPublic);
            }

            foreach (var property in declaring.GetProperties())
            {
                var builder = type.DefineProperty(property.Name, PropertyAttributes.None, property.PropertyType, Type.EmptyTypes);
                if (property.GetMethod is { } getter && emitted.TryGetValue(getter, out var g)) builder.SetGetMethod(g);
                if (property.SetMethod is { } setter && emitted.TryGetValue(setter, out var s)) builder.SetSetMethod(s);
            }

            foreach (var evt in declaring.GetEvents())
            {
                var builder = type.DefineEvent(evt.Name, EventAttributes.None, evt.EventHandlerType!);
                if (evt.AddMethod is { } add && emitted.TryGetValue(add, out var a)) builder.SetAddOnMethod(a);
                if (evt.RemoveMethod is { } remove && emitted.TryGetValue(remove, out var r)) builder.SetRemoveOnMethod(r);
            }
        }

        return type.CreateType();
    }

    private static MethodBuilder EmitMethod(TypeBuilder type, MethodInfo method, bool asPublic)
    {
        var attributes = MethodAttributes.Virtual | MethodAttributes.HideBySig | MethodAttributes.NewSlot;
        attributes |= asPublic ? MethodAttributes.Public : MethodAttributes.Private | MethodAttributes.Final;
        if (method.IsSpecialName) attributes |= MethodAttributes.SpecialName;

        string name = asPublic ? method.Name : method.DeclaringType!.FullName + "." + method.Name;
        var builder = type.DefineMethod(name, attributes);

        var genericMap = new Dictionary<Type, Type>();
        if (method.IsGenericMethodDefinition)
        {
            var sourceArgs = method.GetGenericArguments();
            var targetArgs = builder.DefineGenericParameters(sourceArgs.Select(a => a.Name).ToArray());
            for (int i = 0; i < sourceArgs.Length; i++)
            {
                genericMap[sourceArgs[i]] = targetArgs[i];
            }
            for (int i = 0; i < sourceArgs.Length; i++)
            {
                targetArgs[i].SetGenericParameterAttributes(sourceArgs[i].GenericParameterAttributes);
                var constraints = sourceArgs[i].GetGenericParameterConstraints().Select(c => Map(c, genericMap)).ToArray();
                var baseConstraint = constraints.FirstOrDefault(c => !c.IsInterface);
                if (baseConstraint != null) targetArgs[i].SetBaseTypeConstraint(baseConstraint);
                targetArgs[i].SetInterfaceConstraints(constraints.Where(c => c.IsInterface).ToArray());
            }
        }

        var parameters = method.GetParameters();
        var returnType = Map(method.ReturnType, genericMap);
        builder.SetReturnType(returnType);
        builder.SetParameters(parameters.Select(p => Map(p.ParameterType, genericMap)).ToArray());
        for (int i = 0; i < parameters.Length; i++)
        {
            builder.DefineParameter(i + 1, parameters[i].Attributes & ~ParameterAttributes.HasDefault, parameters[i].Name);
        }

        var il = builder.GetILGenerator();
        for (int i = 0; i < parameters.Length; i++)
        {
            if (!parameters[i].IsOut) continue;
            var elementType = Map(parameters[i].ParameterType.GetElementType()!, genericMap);
            il.Emit(OpCodes.Ldarg, i + 1);
            il.Emit(OpCodes.Initobj, elementType);
        }
        if (returnType != typeof(void))
        {
            var result = il.DeclareLocal(returnType);
            il.Emit(OpCodes.Ldloca, result);
            il.Emit(OpCodes.Initobj, returnType);
            il.Emit(OpCodes.Ldloc, result);
        }
        il.Emit(OpCodes.Ret);

        type.DefineMethodOverride(builder, method);
        return builder;
    }

    private static Type Map(Type type, Dictionary<Type, Type> genericMap)
    {
        if (genericMap.TryGetValue(type, out var mapped)) return mapped;
        if (type.IsByRef) return Map(type.GetElementType()!, genericMap).MakeByRefType();
        if (type.IsArray)
        {
            var element = Map(type.GetElementType()!, genericMap);
            return type.GetArrayRank() == 1 ? element.MakeArrayType() : element.MakeArrayType(type.GetArrayRank());
        }
        if (type.IsGenericType && type.ContainsGenericParameters)
        {
            return type.GetGenericTypeDefinition().MakeGenericType(type.GetGenericArguments().Select(a => Map(a, genericMap)).ToArray());
        }
        return type;
    }
}
