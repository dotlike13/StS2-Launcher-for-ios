using System;
using System.Linq;
using System.Reflection;
using MegaCrit.Sts2.Core.Nodes;

var assembly = typeof(NGame).Assembly;
Console.WriteLine($"assembly={assembly.FullName}");

Type[] types;
try
{
    types = assembly.GetTypes();
}
catch (ReflectionTypeLoadException exception)
{
    types = exception.Types.OfType<Type>().ToArray();
    Console.WriteLine($"loader_errors={exception.LoaderExceptions.Length}");
    foreach (var loaderException in exception.LoaderExceptions.Take(5))
        Console.WriteLine($"loader_error={loaderException?.GetType().Name}: {loaderException?.Message}");
}

var concreteModels = types.Count(type =>
    !type.IsAbstract && HasBaseType(type, "MegaCrit.Sts2.Core.Models.AbstractModel")
);

Console.WriteLine($"types={types.Length}");
Console.WriteLine($"concrete_models={concreteModels}");
Console.WriteLine($"ngame={types.Contains(typeof(NGame))}");

static bool HasBaseType(Type type, string fullName)
{
    for (var current = type.BaseType; current is not null; current = current.BaseType)
    {
        if (current.FullName == fullName)
            return true;
    }

    return false;
}
