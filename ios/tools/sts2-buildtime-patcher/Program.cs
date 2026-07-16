using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: Sts2BuildTimePatcher INPUT_STS2_DLL OUTPUT_STS2_DLL");
    return 2;
}

var inputPath = Path.GetFullPath(args[0]);
var outputPath = Path.GetFullPath(args[1]);
Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);

var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(Path.GetDirectoryName(inputPath)!);

using var assembly = AssemblyDefinition.ReadAssembly(
    inputPath,
    new ReaderParameters { InMemory = true, ReadSymbols = false, AssemblyResolver = resolver }
);
var module = assembly.MainModule;

PatchTaskBool(module, "MegaCrit.Sts2.Core.Nodes.NGame", "InitializePlatform", true);
PatchCompletedTask(module, "MegaCrit.Sts2.Core.Debug.OsDebugInfo", "LogSystemInfo");
PatchVoid(module, "MegaCrit.Sts2.Core.Debug.SentryService", "Initialize");
PatchBool(module, "MegaCrit.Sts2.Core.Saves.PrefsSave", "get_UploadData", false);
PatchGodotFileIoCreateDirectory(module);
PatchAtlasJsonResolver(module);
PatchConsoleLogging(module);
PatchRunCleanupBeforeMenuPreload(module, "ReturnToMainMenu");
PatchRunCleanupBeforeMenuPreload(module, "GoToTimeline");
PatchDeferredGameStartup(module);

assembly.Write(outputPath);
Console.WriteLine($"wrote={outputPath}");
return 0;

static void PatchTaskBool(ModuleDefinition module, string typeName, string methodName, bool value)
{
    var method = FindParameterlessMethod(module, typeName, methodName);
    const string expectedReturnType = "System.Threading.Tasks.Task`1<System.Boolean>";
    if (method.ReturnType.FullName != expectedReturnType)
        throw new InvalidOperationException($"Unexpected return type for {typeName}.{methodName}: {method.ReturnType.FullName}");

    var fromResult = typeof(Task).GetMethods()
        .Single(candidate => candidate.Name == nameof(Task.FromResult) && candidate.IsGenericMethodDefinition);
    var imported = module.ImportReference(fromResult);
    var generic = new GenericInstanceMethod(imported);
    generic.GenericArguments.Add(module.TypeSystem.Boolean);

    ResetBody(method);
    var il = method.Body.GetILProcessor();
    il.Append(il.Create(value ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
    il.Append(il.Create(OpCodes.Call, generic));
    il.Append(il.Create(OpCodes.Ret));
    Console.WriteLine($"patched={typeName}.{methodName} -> Task.FromResult({value.ToString().ToLowerInvariant()})");
}

static void PatchVoid(ModuleDefinition module, string typeName, string methodName)
{
    var method = FindParameterlessMethod(module, typeName, methodName);
    if (method.ReturnType.MetadataType != MetadataType.Void)
        throw new InvalidOperationException($"Unexpected return type for {typeName}.{methodName}: {method.ReturnType.FullName}");

    ResetBody(method);
    method.Body.GetILProcessor().Append(Instruction.Create(OpCodes.Ret));
    Console.WriteLine($"patched={typeName}.{methodName} -> return");
}

static void PatchCompletedTask(ModuleDefinition module, string typeName, string methodName)
{
    var method = FindParameterlessMethod(module, typeName, methodName);
    if (method.ReturnType.FullName != "System.Threading.Tasks.Task")
        throw new InvalidOperationException($"Unexpected return type for {typeName}.{methodName}: {method.ReturnType.FullName}");

    var completedTaskGetter = typeof(Task).GetProperty(nameof(Task.CompletedTask))!.GetMethod!;
    ResetBody(method);
    var il = method.Body.GetILProcessor();
    il.Append(il.Create(OpCodes.Call, module.ImportReference(completedTaskGetter)));
    il.Append(il.Create(OpCodes.Ret));
    Console.WriteLine($"patched={typeName}.{methodName} -> Task.CompletedTask");
}

static void PatchBool(ModuleDefinition module, string typeName, string methodName, bool value)
{
    var method = FindParameterlessMethod(module, typeName, methodName);
    if (method.ReturnType.MetadataType != MetadataType.Boolean)
        throw new InvalidOperationException($"Unexpected return type for {typeName}.{methodName}: {method.ReturnType.FullName}");

    ResetBody(method);
    var il = method.Body.GetILProcessor();
    il.Append(il.Create(value ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
    il.Append(il.Create(OpCodes.Ret));
    Console.WriteLine($"patched={typeName}.{methodName} -> {value.ToString().ToLowerInvariant()}");
}

static void PatchGodotFileIoCreateDirectory(ModuleDefinition module)
{
    const string typeName = "MegaCrit.Sts2.Core.Saves.GodotFileIo";
    var type = module.GetType(typeName)
        ?? throw new InvalidOperationException($"Type not found: {typeName}");
    var method = type.Methods.Single(candidate =>
        candidate.Name == "CreateDirectory"
        && candidate.Parameters.Count == 1
        && candidate.Parameters[0].ParameterType.FullName == "System.String"
    );
    var getFullPath = type.Methods.Single(candidate =>
        candidate.Name == "GetFullPath"
        && candidate.Parameters.Count == 1
        && candidate.Parameters[0].ParameterType.FullName == "System.String"
    );
    var contains = typeof(string).GetMethod(nameof(string.Contains), new[] { typeof(string) })
        ?? throw new InvalidOperationException("string.Contains(string) was not found");

    var firstOriginalInstruction = method.Body.Instructions[0];
    var il = method.Body.GetILProcessor();
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Ldarg_1));
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Call, getFullPath));
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Ldstr, "://"));
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Callvirt, module.ImportReference(contains)));
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Brtrue, firstOriginalInstruction));
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Ret));

    Console.WriteLine($"patched={typeName}.CreateDirectory -> skip non-Godot paths");
}

static void PatchConsoleLogging(ModuleDefinition module)
{
    const string typeName = "MegaCrit.Sts2.Core.Logging.ConsoleLogPrinter";
    var type = module.GetType(typeName)
        ?? throw new InvalidOperationException($"Type not found: {typeName}");
    var method = type.Methods.Single(candidate =>
        candidate.Name == "Print"
        && candidate.Parameters.Count == 3
        && candidate.Parameters[1].ParameterType.FullName == "System.String"
    );
    var globalizePath = module.GetMemberReferences()
        .OfType<MethodReference>()
        .First(candidate =>
            candidate.DeclaringType.FullName == "Godot.ProjectSettings"
            && candidate.Name == "GlobalizePath"
            && candidate.Parameters.Count == 1
            && candidate.Parameters[0].ParameterType.FullName == "System.String"
        );
    var concat = typeof(string).GetMethod(nameof(string.Concat), new[] { typeof(string), typeof(string) })
        ?? throw new InvalidOperationException("string.Concat(string, string) was not found");
    var appendAllText = typeof(File).GetMethod(nameof(File.AppendAllText), new[] { typeof(string), typeof(string) })
        ?? throw new InvalidOperationException("File.AppendAllText(string, string) was not found");

    var firstOriginalInstruction = method.Body.Instructions[0];
    var il = method.Body.GetILProcessor();
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Ldstr, "user://sts2-apple.log"));
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Call, globalizePath));
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Ldarg_2));
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Ldstr, "\n"));
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Call, module.ImportReference(concat)));
    il.InsertBefore(firstOriginalInstruction, il.Create(OpCodes.Call, module.ImportReference(appendAllText)));

    Console.WriteLine($"patched={typeName}.Print -> append user://sts2-apple.log");
}

static void PatchAtlasJsonResolver(ModuleDefinition module)
{
    const string typeName = "MegaCrit.Sts2.Core.Assets.AtlasManager";
    var type = module.GetType(typeName)
        ?? throw new InvalidOperationException($"Type not found: {typeName}");
    var optionsField = type.Fields.Single(field =>
        field.Name == "_jsonOptions"
        && field.FieldType.FullName == "System.Text.Json.JsonSerializerOptions"
    );
    var staticConstructor = type.Methods.Single(method => method.IsConstructor && method.IsStatic);
    var finalReturn = staticConstructor.Body.Instructions.Last(instruction => instruction.OpCode == OpCodes.Ret);

    var jsonAssembly = optionsField.FieldType.Scope;
    var resolverInterface = new TypeReference(
        "System.Text.Json.Serialization.Metadata",
        "IJsonTypeInfoResolver",
        module,
        jsonAssembly
    );
    var resolverType = new TypeReference(
        "System.Text.Json.Serialization.Metadata",
        "DefaultJsonTypeInfoResolver",
        module,
        jsonAssembly
    );
    var resolverConstructor = new MethodReference(".ctor", module.TypeSystem.Void, resolverType)
    {
        HasThis = true
    };
    var resolverSetter = new MethodReference("set_TypeInfoResolver", module.TypeSystem.Void, optionsField.FieldType)
    {
        HasThis = true
    };
    resolverSetter.Parameters.Add(new ParameterDefinition(resolverInterface));

    var il = staticConstructor.Body.GetILProcessor();
    il.InsertBefore(finalReturn, il.Create(OpCodes.Ldsfld, optionsField));
    il.InsertBefore(finalReturn, il.Create(OpCodes.Newobj, resolverConstructor));
    il.InsertBefore(finalReturn, il.Create(OpCodes.Callvirt, resolverSetter));

    Console.WriteLine($"patched={typeName}._jsonOptions -> DefaultJsonTypeInfoResolver");
}

static void PatchRunCleanupBeforeMenuPreload(ModuleDefinition module, string methodName)
{
    const string gameTypeName = "MegaCrit.Sts2.Core.Nodes.NGame";
    const string preloadTypeName = "MegaCrit.Sts2.Core.Assets.PreloadManager";
    const string runManagerTypeName = "MegaCrit.Sts2.Core.Runs.RunManager";

    var method = FindParameterlessMethod(module, gameTypeName, methodName);
    var stateMachineAttribute = method.CustomAttributes.Single(attribute =>
        attribute.AttributeType.FullName == "System.Runtime.CompilerServices.AsyncStateMachineAttribute"
    );
    var stateMachineReference = (TypeReference)stateMachineAttribute.ConstructorArguments.Single().Value;
    var stateMachine = stateMachineReference.Resolve()
        ?? throw new InvalidOperationException($"Could not resolve the async state machine for {gameTypeName}.{methodName}");
    var moveNext = stateMachine.Methods.Single(candidate => candidate.Name == "MoveNext");

    var preloadCall = moveNext.Body.Instructions.Single(instruction =>
        instruction.Operand is MethodReference reference
        && reference.DeclaringType.FullName == preloadTypeName
        && reference.Name == "LoadCommonAndMainMenuAssets"
        && reference.Parameters.Count == 0
    );
    var cleanupCall = moveNext.Body.Instructions.Single(instruction =>
        instruction.Operand is MethodReference reference
        && reference.DeclaringType.FullName == runManagerTypeName
        && reference.Name == "CleanUp"
        && reference.Parameters.Count == 1
        && reference.Parameters[0].ParameterType.MetadataType == MetadataType.Boolean
    );
    var cleanupArgument = cleanupCall.Previous
        ?? throw new InvalidOperationException($"Missing CleanUp argument in {gameTypeName}.{methodName}");
    var instanceGetter = cleanupArgument.Previous
        ?? throw new InvalidOperationException($"Missing RunManager.Instance load in {gameTypeName}.{methodName}");

    if (moveNext.Body.Instructions.IndexOf(cleanupCall) < moveNext.Body.Instructions.IndexOf(preloadCall))
        throw new InvalidOperationException($"{gameTypeName}.{methodName} already cleans up before preloading");
    if (cleanupArgument.OpCode != OpCodes.Ldc_I4_1)
        throw new InvalidOperationException($"Unexpected CleanUp argument opcode in {gameTypeName}.{methodName}: {cleanupArgument.OpCode}");
    if (instanceGetter.Operand is not MethodReference instanceReference
        || instanceReference.DeclaringType.FullName != runManagerTypeName
        || instanceReference.Name != "get_Instance")
    {
        throw new InvalidOperationException($"Unexpected instruction before CleanUp in {gameTypeName}.{methodName}");
    }
    foreach (var instruction in new[] { instanceGetter, cleanupArgument, cleanupCall })
    {
        if (IsInstructionTarget(moveNext, instruction))
            throw new InvalidOperationException($"Cannot safely move targeted instruction {instruction} in {gameTypeName}.{methodName}");
    }

    var earlyInstanceGetter = Instruction.Create(instanceGetter.OpCode, instanceReference);
    var earlyCleanupArgument = Instruction.Create(cleanupArgument.OpCode);
    var earlyCleanupCall = Instruction.Create(cleanupCall.OpCode, (MethodReference)cleanupCall.Operand);
    var il = moveNext.Body.GetILProcessor();
    il.InsertBefore(preloadCall, earlyInstanceGetter);
    il.InsertBefore(preloadCall, earlyCleanupArgument);
    il.InsertBefore(preloadCall, earlyCleanupCall);
    il.Remove(cleanupCall);
    il.Remove(cleanupArgument);
    il.Remove(instanceGetter);

    Console.WriteLine($"patched={gameTypeName}.{methodName} -> RunManager.CleanUp before menu preload");
}

static void PatchDeferredGameStartup(ModuleDefinition module)
{
    const string typeName = "MegaCrit.Sts2.Core.Nodes.NGame";
    const string originalName = "GameStartupWrapper";
    const string launcherName = "Sts2AppleStartGame";

    var type = module.GetType(typeName)
        ?? throw new InvalidOperationException($"Type not found: {typeName}");
    var original = FindParameterlessMethod(module, typeName, originalName);
    if (original.ReturnType.FullName != "System.Threading.Tasks.Task")
        throw new InvalidOperationException($"Unexpected return type for {typeName}.{originalName}: {original.ReturnType.FullName}");

    // Preserve the complete stock startup/error handling implementation under a
    // public name. The launcher assembly compiles against this patched DLL and
    // invokes it only after the user has chosen whether to synchronize saves.
    original.Name = launcherName;
    original.Attributes =
        (original.Attributes & ~MethodAttributes.MemberAccessMask) | MethodAttributes.Public;

    var deferred = new MethodDefinition(
        originalName,
        MethodAttributes.Private | MethodAttributes.HideBySig,
        original.ReturnType
    );
    var completedTaskGetter = typeof(Task).GetProperty(nameof(Task.CompletedTask))!.GetMethod!;
    var deferredIl = deferred.Body.GetILProcessor();
    deferredIl.Append(deferredIl.Create(OpCodes.Call, module.ImportReference(completedTaskGetter)));
    deferredIl.Append(deferredIl.Create(OpCodes.Ret));
    type.Methods.Add(deferred);

    // Cecil keeps call operands bound to the renamed MethodDefinition. Retarget
    // the stock automatic call(s) to the new no-op wrapper while leaving the
    // renamed method body and async state machine intact.
    var retargeted = 0;
    foreach (var candidateType in module.Types.SelectMany(GetTypeAndNestedTypes))
    {
        foreach (var method in candidateType.Methods.Where(method => method.HasBody))
        {
            foreach (var instruction in method.Body.Instructions)
            {
                if (instruction.Operand == original)
                {
                    instruction.Operand = deferred;
                    retargeted++;
                }
            }
        }
    }

    if (retargeted != 1)
        throw new InvalidOperationException($"Expected one automatic {typeName}.{originalName} call, retargeted {retargeted}");

    Console.WriteLine($"patched={typeName}.{originalName} -> deferred; public entry={launcherName}");
}

static IEnumerable<TypeDefinition> GetTypeAndNestedTypes(TypeDefinition type)
{
    yield return type;
    foreach (var nested in type.NestedTypes)
    {
        foreach (var descendant in GetTypeAndNestedTypes(nested))
            yield return descendant;
    }
}

static bool IsInstructionTarget(MethodDefinition method, Instruction candidate)
{
    foreach (var instruction in method.Body.Instructions)
    {
        if (instruction.Operand is Instruction target && target == candidate)
            return true;
        if (instruction.Operand is Instruction[] targets && targets.Contains(candidate))
            return true;
    }

    return method.Body.ExceptionHandlers.Any(handler =>
        handler.TryStart == candidate
        || handler.TryEnd == candidate
        || handler.HandlerStart == candidate
        || handler.HandlerEnd == candidate
        || handler.FilterStart == candidate
    );
}

static MethodDefinition FindParameterlessMethod(ModuleDefinition module, string typeName, string methodName)
{
    var type = module.GetType(typeName)
        ?? throw new InvalidOperationException($"Type not found: {typeName}");
    var candidates = type.Methods
        .Where(method => method.Name == methodName && method.Parameters.Count == 0)
        .ToArray();
    return candidates.Length == 1
        ? candidates[0]
        : throw new InvalidOperationException($"Expected one parameterless {typeName}.{methodName}, found {candidates.Length}");
}

static void ResetBody(MethodDefinition method)
{
    method.Body = new MethodBody(method) { InitLocals = false };
}
