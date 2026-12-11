using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

namespace Everywhere.Mods.Speech.Tests;

internal static class ModReflection
{
    private static readonly MethodInfo HandlerInvokeMethod =
        typeof(Func<string, object?[]?, object?>).GetMethod(nameof(Func<string, object?[]?, object?>.Invoke))!;

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Assembly GetLoadedAssembly(string simpleName)
    {
        foreach (var alc in AssemblyLoadContext.All)
        {
            if (!alc.IsCollectible) continue;

            foreach (var assembly in alc.Assemblies)
            {
                if (string.Equals(assembly.GetName().Name, simpleName, StringComparison.OrdinalIgnoreCase))
                {
                    return assembly;
                }
            }
        }

        throw new InvalidOperationException($"Collectible mod assembly '{simpleName}' is not currently loaded.");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static Type GetType(string assemblySimpleName, string fullTypeName)
    {
        var assembly = GetLoadedAssembly(assemblySimpleName);
        return assembly.GetType(fullTypeName, throwOnError: true)!;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static object CreateInterfaceProxy(
        Type interfaceType,
        Func<string, object?[]?, object?> handler,
        params Type[] additionalInterfaces
    )
    {
        Type[] declaredInterfaces = [interfaceType, .. additionalInterfaces];
        var dynamicAsm = AssemblyBuilder.DefineDynamicAssembly(
            new AssemblyName($"CollectibleProxy_{Guid.NewGuid():N}"),
            AssemblyBuilderAccess.RunAndCollect);
        var module = dynamicAsm.DefineDynamicModule("Main");
        var typeBuilder = module.DefineType(
            "ProxyImpl",
            TypeAttributes.Public | TypeAttributes.Sealed | TypeAttributes.Class,
            typeof(object),
            declaredInterfaces);

        var handlerField = typeBuilder.DefineField(
            "_handler",
            typeof(Func<string, object?[]?, object?>),
            FieldAttributes.Public);

        var allInterfaces = declaredInterfaces.Concat(declaredInterfaces.SelectMany(t => t.GetInterfaces())).Distinct();
        var emitted = new HashSet<string>(StringComparer.Ordinal);

        foreach (var iface in allInterfaces)
        {
            foreach (var method in iface.GetMethods())
            {
                var paramTypes = method.GetParameters().Select(p => p.ParameterType).ToArray();
                var sig = $"{method.Name}({string.Join(",", paramTypes.Select(t => t.AssemblyQualifiedName))})";
                if (!emitted.Add(sig)) continue;

                var mb = typeBuilder.DefineMethod(
                    method.Name,
                    MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.Final | MethodAttributes.NewSlot | MethodAttributes.HideBySig,
                    method.ReturnType,
                    paramTypes);

                var il = mb.GetILGenerator();
                il.Emit(OpCodes.Ldarg_0);
                il.Emit(OpCodes.Ldfld, handlerField);
                il.Emit(OpCodes.Ldstr, method.Name);
                il.Emit(OpCodes.Ldc_I4, paramTypes.Length);
                il.Emit(OpCodes.Newarr, typeof(object));

                for (var i = 0; i < paramTypes.Length; i++)
                {
                    il.Emit(OpCodes.Dup);
                    il.Emit(OpCodes.Ldc_I4, i);
                    il.Emit(OpCodes.Ldarg, i + 1);
                    if (paramTypes[i].IsValueType)
                    {
                        il.Emit(OpCodes.Box, paramTypes[i]);
                    }

                    il.Emit(OpCodes.Stelem_Ref);
                }

                il.Emit(OpCodes.Callvirt, HandlerInvokeMethod);

                if (method.ReturnType == typeof(void))
                {
                    il.Emit(OpCodes.Pop);
                }
                else if (method.ReturnType.IsValueType)
                {
                    il.Emit(OpCodes.Unbox_Any, method.ReturnType);
                }
                else
                {
                    il.Emit(OpCodes.Castclass, method.ReturnType);
                }

                il.Emit(OpCodes.Ret);
                typeBuilder.DefineMethodOverride(mb, method);
            }
        }

        var proxyType = typeBuilder.CreateType();
        var instance = Activator.CreateInstance(proxyType)!;
        proxyType.GetField("_handler")!.SetValue(instance, handler);
        return instance;
    }
}
