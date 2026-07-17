using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length != 2)
{
    Console.Error.WriteLine("usage: Sts2BuildTimePatcher INPUT_DLL OUTPUT_DLL");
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

if (module.Assembly.Name.Name == "SteamKit2")
{
    PatchSteamKitProcessStartTime(module);
    StripStrongName(module.Assembly);
    assembly.Write(outputPath);
    using (var patchedAssembly = AssemblyDefinition.ReadAssembly(
        outputPath,
        new ReaderParameters { InMemory = true, ReadSymbols = false }
    ))
    {
        VerifySteamKitPatch(patchedAssembly.MainModule);
    }
    Console.WriteLine($"wrote={outputPath}");
    return 0;
}

PatchTaskBool(module, "MegaCrit.Sts2.Core.Nodes.NGame", "InitializePlatform", true);
PatchCompletedTask(module, "MegaCrit.Sts2.Core.Debug.OsDebugInfo", "LogSystemInfo");
PatchVoid(module, "MegaCrit.Sts2.Core.Debug.SentryService", "Initialize");
PatchBool(module, "MegaCrit.Sts2.Core.Saves.PrefsSave", "get_UploadData", false);
PatchGodotFileIoCreateDirectory(module);
PatchAtlasJsonResolver(module);
PatchConsoleLogging(module);
PatchAssetLoadingConcurrency(module, 8);
PatchRunSceneReleaseBeforeMenuPreload(module);
PatchDeferredCommonPreloadAfterMenuReturn(module);
PatchDeferredGameStartup(module);

assembly.Write(outputPath);
Console.WriteLine($"wrote={outputPath}");
return 0;

static void PatchSteamKitProcessStartTime(ModuleDefinition module)
{
    const string typeName = "SteamKit2.SteamClient";
    var type = module.GetType(typeName)
        ?? throw new InvalidOperationException($"Type not found: {typeName}");
    var constructor = type.Methods.Single(method =>
        method.IsConstructor
        && !method.IsStatic
        && method.Parameters.Count == 2
        && method.Parameters[0].ParameterType.FullName == "SteamKit2.SteamConfiguration"
        && method.Parameters[1].ParameterType.FullName == "System.String"
    );
    var startTimeCall = constructor.Body.Instructions.Single(instruction =>
        instruction.Operand is MethodReference reference
        && reference.DeclaringType.FullName == "System.Diagnostics.Process"
        && reference.Name == "get_StartTime"
        && reference.Parameters.Count == 0
        && reference.ReturnType.FullName == "System.DateTime"
    );
    var utcNow = typeof(DateTime).GetProperty(nameof(DateTime.UtcNow))?.GetMethod
        ?? throw new InvalidOperationException("DateTime.UtcNow getter was not found");

    // Preserve the constructor's existing Process lifetime and exception
    // handling, but discard the Process instance before replacing the one
    // iOS-unsupported property getter with the platform-safe current time.
    var il = constructor.Body.GetILProcessor();
    il.InsertBefore(startTimeCall, il.Create(OpCodes.Pop));
    startTimeCall.OpCode = OpCodes.Call;
    startTimeCall.Operand = module.ImportReference(utcNow);

    Console.WriteLine(
        $"patched={typeName}..ctor -> DateTime.UtcNow instead of Process.StartTime"
    );
}

static void StripStrongName(AssemblyDefinition assembly)
{
    if (!assembly.Name.HasPublicKey)
        return;

    // The NuGet binary is strong-name signed. Rewriting invalidates that
    // signature, and the upstream private key must not be copied into this
    // project. NativeAOT does not require strong names, so make the local-only
    // patched dependency explicitly unsigned instead of leaving a bad
    // signature in the output.
    assembly.Name.HasPublicKey = false;
    assembly.Name.PublicKey = [];
    assembly.MainModule.Attributes &= ~ModuleAttributes.StrongNameSigned;
    Console.WriteLine("patched=SteamKit2 strong name removed from local patched dependency");
}

static void VerifySteamKitPatch(ModuleDefinition module)
{
    var constructor = module.GetType("SteamKit2.SteamClient")?.Methods.Single(method =>
        method.IsConstructor
        && !method.IsStatic
        && method.Parameters.Count == 2
        && method.Parameters[0].ParameterType.FullName == "SteamKit2.SteamConfiguration"
        && method.Parameters[1].ParameterType.FullName == "System.String"
    ) ?? throw new InvalidOperationException("Patched SteamClient constructor was not found");
    var processStartTimeCalls = constructor.Body.Instructions.Count(instruction =>
        instruction.Operand is MethodReference reference
        && reference.DeclaringType.FullName == "System.Diagnostics.Process"
        && reference.Name == "get_StartTime"
    );
    var utcNowCalls = constructor.Body.Instructions.Count(instruction =>
        instruction.Operand is MethodReference reference
        && reference.DeclaringType.FullName == "System.DateTime"
        && reference.Name == "get_UtcNow"
    );
    if (processStartTimeCalls != 0 || utcNowCalls != 1)
    {
        throw new InvalidOperationException(
            $"SteamKit patch verification failed: Process.StartTime={processStartTimeCalls}, DateTime.UtcNow={utcNowCalls}"
        );
    }
    if (module.Assembly.Name.HasPublicKey
        || (module.Attributes & ModuleAttributes.StrongNameSigned) != 0)
    {
        throw new InvalidOperationException("Patched SteamKit assembly still has a strong name");
    }

    Console.WriteLine(
        "verified=SteamKit2 Process.StartTime calls=0, DateTime.UtcNow calls=1, strong-name=false"
    );
}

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

static void PatchAssetLoadingConcurrency(ModuleDefinition module, int maxConcurrentLoads)
{
    const string typeName = "MegaCrit.Sts2.Core.Assets.AssetLoadingSession";
    const string methodName = "ProcessLoadingQueue";

    if (maxConcurrentLoads is < 1 or > 32)
        throw new ArgumentOutOfRangeException(nameof(maxConcurrentLoads));

    var type = module.GetType(typeName)
        ?? throw new InvalidOperationException($"Type not found: {typeName}");
    var method = type.Methods.Single(candidate =>
        candidate.Name == methodName && candidate.Parameters.Count == 0
    );
    var loadingField = type.Fields.Single(field =>
        field.Name == "_loading"
        && field.FieldType.FullName == "System.Collections.Generic.Queue`1<System.String>"
    );
    var queueCountGetter = method.Body.Instructions.Single(instruction =>
        instruction.Operand is MethodReference reference
        && reference.DeclaringType.FullName == "System.Collections.Generic.Queue`1<System.String>"
        && reference.Name == "get_Count"
        && instruction.Previous?.Operand == loadingField
    );
    var originalLimit = queueCountGetter.Next
        ?? throw new InvalidOperationException($"Missing load limit in {typeName}.{methodName}");

    if (originalLimit.OpCode != OpCodes.Ldc_I4 || originalLimit.Operand is not int value || value != 128)
    {
        throw new InvalidOperationException(
            $"Unexpected load limit in {typeName}.{methodName}: {originalLimit}"
        );
    }

    originalLimit.OpCode = maxConcurrentLoads switch
    {
        1 => OpCodes.Ldc_I4_1,
        2 => OpCodes.Ldc_I4_2,
        3 => OpCodes.Ldc_I4_3,
        4 => OpCodes.Ldc_I4_4,
        5 => OpCodes.Ldc_I4_5,
        6 => OpCodes.Ldc_I4_6,
        7 => OpCodes.Ldc_I4_7,
        8 => OpCodes.Ldc_I4_8,
        _ => OpCodes.Ldc_I4_S,
    };
    originalLimit.Operand = maxConcurrentLoads <= 8 ? null : (sbyte)maxConcurrentLoads;

    Console.WriteLine(
        $"patched={typeName}.{methodName} -> max concurrent loads {maxConcurrentLoads} (was {value})"
    );
}

static void PatchRunSceneReleaseBeforeMenuPreload(ModuleDefinition module)
{
    const string gameTypeName = "MegaCrit.Sts2.Core.Nodes.NGame";
    const string runTypeName = "MegaCrit.Sts2.Core.Nodes.NRun";
    const string sceneContainerTypeName = "MegaCrit.Sts2.Core.Nodes.NSceneContainer";
    const string treeExtensionsTypeName = "MegaCrit.Sts2.Core.Helpers.GodotTreeExtensions";
    const string nodeUtilTypeName = "MegaCrit.Sts2.Core.Nodes.GodotExtensions.NodeUtil";
    const string preloadTypeName = "MegaCrit.Sts2.Core.Assets.PreloadManager";
    const string runManagerTypeName = "MegaCrit.Sts2.Core.Runs.RunManager";

    var method = FindParameterlessMethod(
        module,
        preloadTypeName,
        "LoadCommonAndMainMenuAssets"
    );
    var stateMachineAttribute = method.CustomAttributes.Single(attribute =>
        attribute.AttributeType.FullName == "System.Runtime.CompilerServices.AsyncStateMachineAttribute"
    );
    var stateMachineReference = (TypeReference)stateMachineAttribute.ConstructorArguments.Single().Value;
    var stateMachine = stateMachineReference.Resolve()
        ?? throw new InvalidOperationException(
            $"Could not resolve the async state machine for {preloadTypeName}.{method.Name}"
        );
    var moveNext = stateMachine.Methods.Single(candidate => candidate.Name == "MoveNext");
    var firstCacheCall = moveNext.Body.Instructions.Single(instruction =>
        instruction.Operand is MethodReference reference
        && reference.DeclaringType.FullName == preloadTypeName
        && reference.Name == "get_Cache"
        && reference.Parameters.Count == 0
    );
    var unloadMissedCacheCall = firstCacheCall.Next;
    if (unloadMissedCacheCall?.Operand is not MethodReference unloadMissedCache
        || unloadMissedCache.Name != "UnloadMissedCacheAssets")
    {
        throw new InvalidOperationException(
            $"Could not locate cache eviction in {preloadTypeName}.{method.Name}"
        );
    }
    var continueFullPreload = unloadMissedCacheCall.Next
        ?? throw new InvalidOperationException("Missing full preload continuation");
    var assetLoadGetResult = moveNext.Body.Instructions.Single(instruction =>
        instruction.Operand is MethodReference reference
        && reference.Name == "GetResult"
        && reference.DeclaringType.FullName
            == "System.Runtime.CompilerServices.TaskAwaiter`1<MegaCrit.Sts2.Core.Assets.AssetLoadingSession>"
    );
    var successfulCompletionLeave = assetLoadGetResult.Next?.Next;
    if (successfulCompletionLeave?.Operand is not Instruction successfulCompletion
        || successfulCompletionLeave.OpCode.Code is not (Code.Leave or Code.Leave_S))
    {
        throw new InvalidOperationException(
            $"Could not locate successful completion in {preloadTypeName}.{method.Name}"
        );
    }
    var gameType = module.GetType(gameTypeName)
        ?? throw new InvalidOperationException($"Type not found: {gameTypeName}");
    var runType = module.GetType(runTypeName)
        ?? throw new InvalidOperationException($"Type not found: {runTypeName}");
    var sceneContainerType = module.GetType(sceneContainerTypeName)
        ?? throw new InvalidOperationException($"Type not found: {sceneContainerTypeName}");
    var treeExtensionsType = module.GetType(treeExtensionsTypeName)
        ?? throw new InvalidOperationException($"Type not found: {treeExtensionsTypeName}");
    var runManagerType = module.GetType(runManagerTypeName)
        ?? throw new InvalidOperationException($"Type not found: {runManagerTypeName}");
    var nodeUtilType = module.GetType(nodeUtilTypeName)
        ?? throw new InvalidOperationException($"Type not found: {nodeUtilTypeName}");
    var gameInstanceGetter = gameType.Methods.Single(candidate =>
        candidate.Name == "get_Instance" && candidate.Parameters.Count == 0
    );
    var rootSceneContainerGetter = gameType.Methods.Single(candidate =>
        candidate.Name == "get_RootSceneContainer" && candidate.Parameters.Count == 0
    );
    var currentSceneGetter = sceneContainerType.Methods.Single(candidate =>
        candidate.Name == "get_CurrentScene" && candidate.Parameters.Count == 0
    );
    var removeChildSafely = treeExtensionsType.Methods.Single(candidate =>
        candidate.Name == "RemoveChildSafely" && candidate.Parameters.Count == 2
    );
    var queueFreeSafely = treeExtensionsType.Methods.Single(candidate =>
        candidate.Name == "QueueFreeSafely" && candidate.Parameters.Count == 1
    );
    var runManagerInstanceGetter = runManagerType.Methods.Single(candidate =>
        candidate.Name == "get_Instance" && candidate.Parameters.Count == 0
    );
    var cleanup = runManagerType.Methods.Single(candidate =>
        candidate.Name == "CleanUp"
        && candidate.Parameters.Count == 1
        && candidate.Parameters[0].ParameterType.MetadataType == MetadataType.Boolean
    );
    var loadMainMenuEssentials = module.GetType(preloadTypeName)?.Methods.Single(candidate =>
        candidate.Name == "LoadMainMenuEssentials"
        && candidate.Parameters.Count == 0
        && candidate.ReturnType.FullName == "System.Threading.Tasks.Task"
    ) ?? throw new InvalidOperationException(
        $"Method not found: {preloadTypeName}.LoadMainMenuEssentials"
    );
    var awaitProcessFrame = nodeUtilType.Methods.Single(candidate =>
        candidate.Name == "AwaitProcessFrame"
        && candidate.Parameters.Count == 2
        && candidate.Parameters[1].ParameterType.FullName == "System.Threading.CancellationToken"
    );
    var methodReferences = module.Types
        .SelectMany(GetTypeAndNestedTypes)
        .SelectMany(type => type.Methods)
        .Where(candidate => candidate.HasBody)
        .SelectMany(candidate => candidate.Body.Instructions)
        .Select(instruction => instruction.Operand)
        .OfType<MethodReference>()
        .ToArray();
    var getFrameAwaiter = methodReferences.First(reference =>
        reference.Name == "GetAwaiter"
        && reference.DeclaringType is GenericInstanceType declaringType
        && declaringType.ElementType.FullName == "System.Threading.Tasks.Task`1"
        && declaringType.GenericArguments.Count == 1
        && declaringType.GenericArguments[0].MetadataType == MetadataType.Single
    );
    var frameAwaiterIsCompleted = methodReferences.First(reference =>
        reference.Name == "get_IsCompleted"
        && reference.DeclaringType is GenericInstanceType declaringType
        && declaringType.ElementType.FullName == "System.Runtime.CompilerServices.TaskAwaiter`1"
        && declaringType.GenericArguments.Count == 1
        && declaringType.GenericArguments[0].MetadataType == MetadataType.Single
    );
    var frameAwaiterType = frameAwaiterIsCompleted.DeclaringType;
    var frameAwaiterGetResult = methodReferences.First(reference =>
        reference.Name == "GetResult"
        && reference.DeclaringType.FullName == frameAwaiterType.FullName
        && reference.Parameters.Count == 0
    );
    var collectGarbage = methodReferences.First(reference =>
        reference.DeclaringType.FullName == "System.GC"
        && reference.Name == "Collect"
        && reference.Parameters.Count == 0
    );
    var taskGetAwaiter = module.ImportReference(
        typeof(Task).GetMethod(nameof(Task.GetAwaiter), Type.EmptyTypes)
            ?? throw new InvalidOperationException("Task.GetAwaiter() was not found")
    );
    var taskAwaiterType = module.ImportReference(typeof(System.Runtime.CompilerServices.TaskAwaiter));
    var taskAwaiterIsCompleted = module.ImportReference(
        typeof(System.Runtime.CompilerServices.TaskAwaiter)
            .GetProperty(nameof(System.Runtime.CompilerServices.TaskAwaiter.IsCompleted))?.GetMethod
            ?? throw new InvalidOperationException("TaskAwaiter.IsCompleted was not found")
    );
    var taskAwaiterGetResult = module.ImportReference(
        typeof(System.Runtime.CompilerServices.TaskAwaiter)
            .GetMethod(nameof(System.Runtime.CompilerServices.TaskAwaiter.GetResult), Type.EmptyTypes)
            ?? throw new InvalidOperationException("TaskAwaiter.GetResult() was not found")
    );
    var awaitUnsafeTemplate = moveNext.Body.Instructions
        .Select(instruction => instruction.Operand)
        .OfType<GenericInstanceMethod>()
        .Single(reference => reference.Name == "AwaitUnsafeOnCompleted");
    var awaitFrameUnsafe = new GenericInstanceMethod(awaitUnsafeTemplate.ElementMethod);
    awaitFrameUnsafe.GenericArguments.Add(frameAwaiterType);
    awaitFrameUnsafe.GenericArguments.Add(stateMachineReference);
    var awaitEssentialsUnsafe = new GenericInstanceMethod(awaitUnsafeTemplate.ElementMethod);
    awaitEssentialsUnsafe.GenericArguments.Add(taskAwaiterType);
    awaitEssentialsUnsafe.GenericArguments.Add(stateMachineReference);

    var stateField = stateMachine.Fields.Single(field => field.Name == "<>1__state");
    var builderField = stateMachine.Fields.Single(field => field.Name == "<>t__builder");
    var stateLocal = moveNext.Body.Variables.Single(variable =>
        variable.Index == 0 && variable.VariableType.MetadataType == MetadataType.Int32
    );
    var initialStateBranch = moveNext.Body.Instructions
        .TakeWhile(instruction => instruction != firstCacheCall)
        .Single(instruction =>
            instruction.OpCode.Code == Code.Brfalse_S && instruction.Operand is Instruction
        );
    var methodReturn = moveNext.Body.Instructions.Last(instruction => instruction.OpCode == OpCodes.Ret);

    var oldRun = new VariableDefinition(runType);
    var frameAwaiter = new VariableDefinition(frameAwaiterType);
    var essentialsAwaiter = new VariableDefinition(taskAwaiterType);
    var cancellationToken = new VariableDefinition(awaitProcessFrame.Parameters[1].ParameterType);
    moveNext.Body.Variables.Add(oldRun);
    moveNext.Body.Variables.Add(frameAwaiter);
    moveNext.Body.Variables.Add(essentialsAwaiter);
    moveNext.Body.Variables.Add(cancellationToken);
    var frameAwaiterField = new FieldDefinition(
        "<>u__sts2Frame",
        FieldAttributes.Private,
        frameAwaiterType
    );
    var returningFromRunField = new FieldDefinition(
        "<>7__sts2ReturningFromRun",
        FieldAttributes.Private,
        module.TypeSystem.Boolean
    );
    var essentialsAwaiterField = new FieldDefinition(
        "<>u__sts2Essentials",
        FieldAttributes.Private,
        taskAwaiterType
    );
    stateMachine.Fields.Add(frameAwaiterField);
    stateMachine.Fields.Add(returningFromRunField);
    stateMachine.Fields.Add(essentialsAwaiterField);
    moveNext.Body.InitLocals = true;

    var il = moveNext.Body.GetILProcessor();
    var releaseStart = il.Create(OpCodes.Call, gameInstanceGetter);
    var frameResume = il.Create(OpCodes.Nop);
    var frameGetResult = il.Create(OpCodes.Nop);
    var essentialsResume = il.Create(OpCodes.Nop);
    var essentialsGetResult = il.Create(OpCodes.Nop);

    var dispatchFrameState = il.Create(OpCodes.Ldloc, stateLocal);
    var dispatchFrameValue = il.Create(OpCodes.Ldc_I4_1);
    var dispatchFrameBranch = il.Create(OpCodes.Beq, frameResume);
    var dispatchEssentialsState = il.Create(OpCodes.Ldloc, stateLocal);
    var dispatchEssentialsValue = il.Create(OpCodes.Ldc_I4_2);
    var dispatchEssentialsBranch = il.Create(OpCodes.Beq, essentialsResume);
    il.InsertAfter(initialStateBranch, dispatchFrameState);
    il.InsertAfter(dispatchFrameState, dispatchFrameValue);
    il.InsertAfter(dispatchFrameValue, dispatchFrameBranch);
    il.InsertAfter(dispatchFrameBranch, dispatchEssentialsState);
    il.InsertAfter(dispatchEssentialsState, dispatchEssentialsValue);
    il.InsertAfter(dispatchEssentialsValue, dispatchEssentialsBranch);

    il.InsertBefore(firstCacheCall, releaseStart);
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Callvirt, rootSceneContainerGetter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Callvirt, currentSceneGetter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Isinst, runType));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Stloc, oldRun));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldloc, oldRun));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Brfalse, firstCacheCall));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldc_I4_1));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Stfld, returningFromRunField));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Call, gameInstanceGetter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Callvirt, rootSceneContainerGetter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldloc, oldRun));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Call, removeChildSafely));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Call, runManagerInstanceGetter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldc_I4_1));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Callvirt, cleanup));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldloc, oldRun));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Call, queueFreeSafely));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Call, gameInstanceGetter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldloca, cancellationToken));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Initobj, cancellationToken.VariableType));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldloc, cancellationToken));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Call, awaitProcessFrame));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Callvirt, getFrameAwaiter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Stloc, frameAwaiter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldloca, frameAwaiter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Call, frameAwaiterIsCompleted));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Brtrue, frameGetResult));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldc_I4_1));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Dup));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Stloc, stateLocal));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Stfld, stateField));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldloc, frameAwaiter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Stfld, frameAwaiterField));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldflda, builderField));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldloca, frameAwaiter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Call, awaitFrameUnsafe));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Leave, methodReturn));
    il.InsertBefore(firstCacheCall, frameResume);
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldfld, frameAwaiterField));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Stloc, frameAwaiter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldflda, frameAwaiterField));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Initobj, frameAwaiterType));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldc_I4_M1));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Dup));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Stloc, stateLocal));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Stfld, stateField));
    il.InsertBefore(firstCacheCall, frameGetResult);
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Ldloca, frameAwaiter));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Call, frameAwaiterGetResult));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Pop));
    il.InsertBefore(firstCacheCall, il.Create(OpCodes.Call, collectGarbage));

    // A menu return must first evict the run-only cache and wait for the small
    // essential menu set. Loading the broad Common set while the run's native
    // resources are still being retired pushes physical devices over their
    // memory limit. Startup (where there is no NRun) keeps the stock path.
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldfld, returningFromRunField));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Brfalse, continueFullPreload));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Call, loadMainMenuEssentials));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Callvirt, taskGetAwaiter));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Stloc, essentialsAwaiter));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldloca, essentialsAwaiter));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Call, taskAwaiterIsCompleted));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Brtrue, essentialsGetResult));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldc_I4_2));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Dup));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Stloc, stateLocal));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Stfld, stateField));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldloc, essentialsAwaiter));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Stfld, essentialsAwaiterField));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldflda, builderField));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldloca, essentialsAwaiter));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Call, awaitEssentialsUnsafe));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Leave, methodReturn));
    il.InsertBefore(continueFullPreload, essentialsResume);
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldfld, essentialsAwaiterField));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Stloc, essentialsAwaiter));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldflda, essentialsAwaiterField));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Initobj, taskAwaiterType));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldc_I4_M1));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Dup));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Stloc, stateLocal));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Stfld, stateField));
    il.InsertBefore(continueFullPreload, essentialsGetResult);
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Ldloca, essentialsAwaiter));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Call, taskAwaiterGetResult));
    il.InsertBefore(continueFullPreload, il.Create(OpCodes.Leave, successfulCompletion));

    foreach (var handler in moveNext.Body.ExceptionHandlers.Where(handler =>
        handler.TryStart == firstCacheCall
    ))
    {
        handler.TryStart = releaseStart;
    }

    ExpandShortBranches(moveNext);

    Console.WriteLine(
        $"patched={preloadTypeName}.{method.Name} -> release active NRun and wait for menu essentials before returning"
    );
}

static void PatchDeferredCommonPreloadAfterMenuReturn(ModuleDefinition module)
{
    const string gameTypeName = "MegaCrit.Sts2.Core.Nodes.NGame";
    const string taskHelperTypeName = "MegaCrit.Sts2.Core.Helpers.TaskHelper";

    var gameType = module.GetType(gameTypeName)
        ?? throw new InvalidOperationException($"Type not found: {gameTypeName}");
    var returnToMainMenu = gameType.Methods.Single(candidate =>
        candidate.Name == "ReturnToMainMenu"
        && candidate.Parameters.Count == 0
    );
    var stateMachineAttribute = returnToMainMenu.CustomAttributes.Single(attribute =>
        attribute.AttributeType.FullName == "System.Runtime.CompilerServices.AsyncStateMachineAttribute"
    );
    var stateMachine = ((TypeReference)stateMachineAttribute.ConstructorArguments.Single().Value).Resolve()
        ?? throw new InvalidOperationException("Could not resolve ReturnToMainMenu state machine");
    var moveNext = stateMachine.Methods.Single(candidate => candidate.Name == "MoveNext");
    var thisField = stateMachine.Fields.Single(field =>
        field.Name == "<>4__this" && field.FieldType.FullName == gameTypeName
    );
    var loadMainMenuCall = moveNext.Body.Instructions.Single(instruction =>
        instruction.Operand is MethodReference reference
        && reference.DeclaringType.FullName == gameTypeName
        && reference.Name == "LoadMainMenu"
        && reference.Parameters.Count == 1
    );
    var loadMainMenuGetResult = moveNext.Body.Instructions
        .SkipWhile(instruction => instruction != loadMainMenuCall)
        .First(instruction =>
            instruction.Operand is MethodReference reference
            && reference.DeclaringType.FullName == "System.Runtime.CompilerServices.TaskAwaiter"
            && reference.Name == "GetResult"
            && reference.Parameters.Count == 0
        );
    var deferredPreload = gameType.Methods.Single(candidate =>
        candidate.Name == "LoadDeferredStartupAssetsAsync"
        && candidate.Parameters.Count == 0
        && candidate.ReturnType.FullName == "System.Threading.Tasks.Task"
    );
    var taskHelperType = module.GetType(taskHelperTypeName)
        ?? throw new InvalidOperationException($"Type not found: {taskHelperTypeName}");
    var runSafely = taskHelperType.Methods.Single(candidate =>
        candidate.Name == "RunSafely"
        && candidate.Parameters.Count == 1
        && candidate.Parameters[0].ParameterType.FullName == "System.Threading.Tasks.Task"
    );

    var il = moveNext.Body.GetILProcessor();
    var continuation = loadMainMenuGetResult.Next
        ?? throw new InvalidOperationException("ReturnToMainMenu completion has no continuation");
    il.InsertBefore(continuation, il.Create(OpCodes.Ldarg_0));
    il.InsertBefore(continuation, il.Create(OpCodes.Ldfld, thisField));
    il.InsertBefore(continuation, il.Create(OpCodes.Call, deferredPreload));
    il.InsertBefore(continuation, il.Create(OpCodes.Call, runSafely));
    il.InsertBefore(continuation, il.Create(OpCodes.Pop));
    ExpandShortBranches(moveNext);

    Console.WriteLine(
        $"patched={gameTypeName}.ReturnToMainMenu -> start deferred Common preload after menu is visible"
    );
}

static void ExpandShortBranches(MethodDefinition method)
{
    foreach (var instruction in method.Body.Instructions)
    {
        instruction.OpCode = instruction.OpCode.Code switch
        {
            Code.Br_S => OpCodes.Br,
            Code.Brfalse_S => OpCodes.Brfalse,
            Code.Brtrue_S => OpCodes.Brtrue,
            Code.Beq_S => OpCodes.Beq,
            Code.Bge_S => OpCodes.Bge,
            Code.Bge_Un_S => OpCodes.Bge_Un,
            Code.Bgt_S => OpCodes.Bgt,
            Code.Bgt_Un_S => OpCodes.Bgt_Un,
            Code.Ble_S => OpCodes.Ble,
            Code.Ble_Un_S => OpCodes.Ble_Un,
            Code.Blt_S => OpCodes.Blt,
            Code.Blt_Un_S => OpCodes.Blt_Un,
            Code.Bne_Un_S => OpCodes.Bne_Un,
            Code.Leave_S => OpCodes.Leave,
            _ => instruction.OpCode,
        };
    }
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
