using Microsoft.CodeAnalysis;
using System.Diagnostics;

namespace Reinterop
{
    internal class MethodsImplementedInCpp
    {
        public static void Generate(ReinteropGenerationContext context, TypeToGenerate item, GeneratedResult result)
        {
            Debug.Assert(result.CppImplementationInvoker != null);
            if (result.CppImplementationInvoker == null)
                return;
            if (result.CSharpPartialMethodDefinitions == null)
                return;

            // Add functions to create and destroy the implementation class instance.
            CppType wrapperType = result.CppDefinition.Type;
            CppType implType = result.CppImplementationInvoker.ImplementationType;
            CppType objectHandleType = CppObjectHandle.GetCppType(context);

            // We only need a C++ instance if any partial methods are non-static
            bool needsInstance = !item.ImplementationStaticOnly && item.MethodsImplementedInCpp.Any(m => !m.IsStatic);
            result.CSharpPartialMethodDefinitions.needsInstance = needsInstance;

            if (needsInstance)
            {
                string createName = $$"""{{wrapperType.GetFullyQualifiedName(false).Replace("::", "_")}}_CreateImplementation""";
                result.CppImplementationInvoker.Functions.Add(new(
                    Content:
                        $$"""
                    #if defined(_WIN32)
                    __declspec(dllexport)
                    #endif
                    void* {{createName}}(void* handle) {
                      const {{wrapperType.GetFullyQualifiedName()}} wrapper{{{objectHandleType.GetFullyQualifiedName()}}(handle)};
                      auto pImpl = new {{implType.GetFullyQualifiedName()}}(wrapper);
                      pImpl->addReference();
                      return reinterpret_cast<void*>(pImpl);
                    }
                    """,
                    TypeDefinitionsReferenced: new[]
                    {
                    wrapperType,
                    implType,
                    objectHandleType,
                    }));

                result.CSharpPartialMethodDefinitions.Methods.Add(new(
                    methodDefinition:
                        $$"""
                    private void CreateImplementation()
                    {
                        Reinterop.ReinteropInitializer.Initialize();
                        System.Diagnostics.Debug.Assert(this._implementation == null, "Implementation is already created. Be sure to call CreateImplementation only once.");
                        this._implementation = new ImplementationHandle(this);
                    }
                    """,
                    interopFunctionDeclaration:
                        $$"""
                    [DllImport("{{context.NativeLibraryName}}", CallingConvention=CallingConvention.Cdecl)]
                    private static extern System.IntPtr {{createName}}(System.IntPtr thiz);
                    """));

                string destroyName = $$"""{{wrapperType.GetFullyQualifiedName(false).Replace("::", "_")}}_DestroyImplementation""";
                result.CppImplementationInvoker.Functions.Add(new(
                    Content:
                        $$"""
                    #if defined(_WIN32)
                    __declspec(dllexport)
                    #endif
                    void {{destroyName}}(void* pImpl) {
                      auto pImplTyped = reinterpret_cast<{{implType.GetFullyQualifiedName()}}*>(pImpl);
                      if (pImplTyped) pImplTyped->releaseReference();
                    }
                    """,
                    TypeDefinitionsReferenced: new[]
                    {
                    wrapperType,
                    implType,
                    objectHandleType
                    }));

                // Always add a protected DisposeImplementation method.
                // This method must take a raw IntPtr to the implementation, rather than an ImplementationHandle.
                // Otherwise .NET (or at least Unity's Mono) will complain that the handle has already been closed
                // when we try to call the destroy method using it.
                result.CSharpPartialMethodDefinitions.Methods.Add(new(
                    methodDefinition:
                        $$"""
                    protected void DisposeImplementation()
                    {
                        if (this._implementation != null && !this._implementation.IsInvalid)
                            this._implementation.Dispose();
                        this._implementation = null;
                    }
                    """,
                    interopFunctionDeclaration:
                        $$"""
                    [DllImport("{{context.NativeLibraryName}}", CallingConvention=CallingConvention.Cdecl)]
                    private static extern void {{destroyName}}(System.IntPtr implementation);
                    """));

                // If there is no parameterless Dispose Method, add one. If the base class has one, call it (and mark it override if needed).
                // But if the other half of this partial class implements Dispose, it's on the implementer of that other class to
                // arrange for DisposeImplementation to be called themselves.
                if (!item.Type.GetMembers("Dispose").Where(symbol => symbol is IMethodSymbol method && method.Parameters.Length == 0).Any())
                {
                    IMethodSymbol? baseDisposeMethod = CSharpTypeUtility.FindMembers(item.Type, "Dispose").Where(symbol => symbol is IMethodSymbol method && method.Parameters.Length == 0).FirstOrDefault() as IMethodSymbol;
                    result.CSharpPartialMethodDefinitions.Methods.Add(new(
                        methodDefinition:
                            $$"""
                        public {{(baseDisposeMethod != null && baseDisposeMethod.IsVirtual ? "override " : "")}}void Dispose()
                        {
                            {{(baseDisposeMethod != null
                                        ? "base.Dispose();" // call the base class dispose if there is one.
                                        : ""
                                    )}}
                            this.DisposeImplementation();
                        }
                        """));
                }

                // If the class has no explicit constructors at all, add a default one.
                bool hasConstructor = item.Type.GetMembers().Where(m =>
                {
                    IMethodSymbol? method = m as IMethodSymbol;
                    if (method == null)
                        return false;

                    if (method.MethodKind != MethodKind.Constructor)
                        return false;

                    if (method.IsImplicitlyDeclared)
                        return false;

                    return true;
                }).Any();

                if (!hasConstructor)
                {
                    result.CSharpPartialMethodDefinitions.Methods.Add(new(
                        methodDefinition:
                            $$"""
                        public {{wrapperType.Name}}()
                        {
                            CreateImplementation();
                        }
                        """,
                        interopFunctionDeclaration: ""));
                }
            }

            // Add functions for other methods.
            foreach (IMethodSymbol method in item.MethodsImplementedInCpp)
            {
                // Do not generate CreateImplementation or Dispose methods.
                if (method.Name == "CreateImplementation" || method.Name == "Dispose")
                    continue;

                if (GeneratorDiagnostics.ReportUnsupportedRefKindsImplementedInCpp(context, method))
                    continue;

                GenerateMethod(context, item, result, method);
            }

            // Add a method to the C++ wrapper that allows access to the C++ implementation.
            if (needsInstance)
            {
                CSharpType csWrapperType = CSharpType.FromSymbol(context, item.Type);

                CSharpType intPtrType = CSharpType.FromSymbol(context, context.Compilation.GetSpecialType(SpecialType.System_IntPtr));
                CSharpFunctionCallableFromCpp getPointer = new CSharpFunctionCallableFromCpp(context, item.Type)
                    .Name("GetNativeImplementationPointer")
                    .Private(true)
                    // Ideally the wrapper for NativeImplementation would return an ImplementationHandle.
                    // But Mono explodes, saying a managed function returning a SafeHandle is not implemented.
                    // So just use an IntPtr here instead.
                    .ReturnType(intPtrType)
                    .Body(new NativeImplementationBody());

                // The interop call returns a raw pointer to the C++ implementation object, not a wrapped handle.
                CppFunction nativeImplementationRecipe = new CppFunction(context, result.Type, "NativeImplementation")
                    .ReturnType(implType.AsReference())
                    .DefinitionBody([
                        new CppReturn(new CppUnary("*", CppCast.Static(
                            implType.AsPointer(),
                            new CppCall(
                                new CppIdentifier(getPointer.Name()!),
                                []
                            )
                        )))
                    ]);

                result.InteropFunctions.Add(getPointer);
                result.ExtraCppFunctions.Add(nativeImplementationRecipe);
            }
        }

        private sealed class NativeImplementationBody : IGenerateCSharpBody
        {
            public IEnumerable<CSharpStatement> GenerateBody(ReinteropGenerationContext context, CSharpFunctionCallableFromCpp function)
            {
                yield return new CSharpIf(
                    new CSharpBinary("==", CSharpIdentifier.Thiz, new CSharpLiteral("null")),
                    [new CSharpReturn(new CSharpLiteral("System.IntPtr.Zero"))]);
                yield return new CSharpReturn(new CSharpCall(
                    new CSharpMemberAccess(
                        new CSharpMemberAccess(CSharpIdentifier.Thiz, "NativeImplementation"),
                        "DangerousGetHandle"),
                    []));
            }
        }

        private static void GenerateMethod(ReinteropGenerationContext context, TypeToGenerate item, GeneratedResult result, IMethodSymbol method)
        {
            if (result.CppImplementationInvoker == null)
                return;
            if (result.CSharpPartialMethodDefinitions == null)
                return;

            CppType wrapperType = result.CppDefinition.Type;
            CppType implType = result.CppImplementationInvoker.ImplementationType;

            CppType returnType = CppType.FromCSharp(context, CSharpType.FromSymbol(context, method.ReturnType)).AsReturnType();
            CppType interopReturnType = returnType.AsInteropType();
            var parameters = method.Parameters.Select(parameter =>
            {
                CppType type = CppType.FromCSharp(context, CSharpType.FromSymbol(context, parameter.Type)).AsParameterType();
                return (ParameterName: parameter.Name, CallSiteName: parameter.Name, Type: type, InteropType: type.AsInteropType());
            });

            string name = $"{wrapperType.GetFullyQualifiedName(false).Replace("::", "_")}_{method.Name}";

            CppType objectHandleType = CppObjectHandle.GetCppType(context);

            // Start off assuming a static method.
            CppExpression callTarget = new CppIdentifier($"{implType.GetFullyQualifiedName()}::{method.Name}");
            List<CppStatement> setupStatements = [];

            // If it's an instance method, we need some extra parameters.
            if (!method.IsStatic)
            {
                // Only add the C++ instance pointer if we're using a C++ instance.
                if (!item.ImplementationStaticOnly)
                {
                    parameters = new[]
                    {
                        (ParameterName: "pImpl", CallSiteName: "", Type: CppType.VoidPointer, InteropType: CppType.VoidPointer.AsInteropType())
                    }.Concat(parameters);
                    setupStatements.Add(new CppVariableDeclaration(
                        implType.AsPointer(),
                        "pImplTyped",
                        CppCast.Reinterpret(implType.AsPointer(), new CppIdentifier("pImpl"))));
                    callTarget = new CppPointerMemberAccess(new CppIdentifier("pImplTyped"), method.Name);
                }

                parameters = new[]
                {
                    (ParameterName: "handle", CallSiteName: "wrapper", Type: CppType.VoidPointer, InteropType: CppType.VoidPointer.AsInteropType()),
                }.Concat(parameters);
                setupStatements.Add(new CppVariableDeclaration(
                    wrapperType.AsConst(),
                    "wrapper",
                    new CppCall(new CppIdentifier(objectHandleType), [new CppIdentifier("handle")]),
                    UseBracedInitialization: true));
            }

            bool hasStructRewrite = false;
            bool hasNullableStructReturnRewrite = false;
            if (returnType.Kind == InteropTypeKind.BlittableStruct)
            {
                CppType originalInteropReturnType = interopReturnType;
                interopReturnType = CppType.Void;

                parameters = parameters.Concat(new[]
                {
                    (ParameterName: "pReturnValue", CallSiteName: "", Type: returnType.AsReference(), InteropType: originalInteropReturnType.AsPointer())
                });

                hasStructRewrite = true;
            }
            else if (returnType.Kind == InteropTypeKind.Nullable && interopReturnType.Kind == InteropTypeKind.BlittableStruct)
            {
                CppType originalInteropReturnType = interopReturnType;
                interopReturnType = CppType.UInt8;

                parameters = parameters.Concat(new[]
                {
                    (ParameterName: "pReturnValue", CallSiteName: "", Type: originalInteropReturnType.AsReference(), InteropType: originalInteropReturnType.AsPointer())
                });

                hasStructRewrite = true;
                hasNullableStructReturnRewrite = true;
            }

            var parameterList = parameters.Select(parameter => $"{parameter.InteropType.GetFullyQualifiedName()} {parameter.ParameterName}");
            var callParameterList = parameters
                .Where(parameter => parameter.CallSiteName.Length > 0)
                .Select(parameter => parameter.Type.GetConversionFromInteropTypeExpression(context, new CppIdentifier(parameter.CallSiteName)));

            string parameterListString = string.Join(", ", parameterList.Concat(new[] {"void** reinteropException"}));
            CppExpression call = new CppCall(callTarget, callParameterList.ToList());
            List<CppStatement> implementationStatements = [];
            if (returnType == CppType.Void)
            {
                implementationStatements.Add(new CppExpressionStatement(call));
            }
            else
            {
                implementationStatements.Add(new CppVariableDeclaration(returnType, "result", call));
                if (returnType.Kind == InteropTypeKind.BlittableStruct)
                {
                    implementationStatements.Add(new CppAssignment(
                        new CppUnary("*", new CppIdentifier("pReturnValue")),
                        new CppMove(new CppIdentifier("result"))));
                }
                else if (hasNullableStructReturnRewrite)
                {
                    implementationStatements.Add(new CppIf(
                        new CppCall(new CppMemberAccess(new CppIdentifier("result"), "has_value"), []),
                        [
                            new CppAssignment(
                                new CppUnary("*", new CppIdentifier("pReturnValue")),
                                new CppMove(new CppCall(new CppMemberAccess(new CppIdentifier("result"), "value"), []))),
                            new CppReturn(CppLiteral.True)
                        ],
                        [new CppReturn(CppLiteral.False)]));
                }
                else
                {
                    implementationStatements.Add(new CppReturn(returnType.GetConversionToInteropTypeExpression(context, "result")));
                }
            }

            List<CppStatement> onException = [];
            if (interopReturnType != CppType.Void)
            {
                if (interopReturnType.Flags.HasFlag(CppTypeFlags.Pointer))
                    onException.Add(new CppReturn(CppLiteral.Nullptr));
                else
                    onException.Add(new CppReturn(new CppCall(new CppIdentifier(interopReturnType), [])));
            }

            IReadOnlyList<CppStatement> tryBody = setupStatements.Concat(implementationStatements).ToList();
            IReadOnlyList<CppStatement> exceptionHandling = CppInterop.TranslateExceptionsToOutParameter(tryBody, onException);

            result.CppImplementationInvoker.Functions.Add(new(
                Content:
                    $$"""
                    #if defined(_WIN32)
                    __declspec(dllexport)
                    #endif
                    {{interopReturnType.GetFullyQualifiedName()}} {{name}}({{parameterListString}}) {
                        {{new[] { CppPrinter.Print(exceptionHandling) }.JoinAndIndent("    ")}}
                    }
                    """,
                TypeDefinitionsReferenced: new[]
                {
                    wrapperType,
                    implType,
                    returnType,
                    objectHandleType,
                    CppReinteropException.GetCppType(context),
                    CSharpReinteropException.GetCppWrapperType(context),
                    CppType.FromCSharp(context, CSharpType.FromSymbol(context, context.Compilation.GetSpecialType(SpecialType.System_String)))
                }.Concat(parameters.Select(parameter => parameter.Type))
                 .Concat(parameters.Select(parameter => parameter.InteropType)),
                AdditionalIncludes: hasStructRewrite ? new[] { "<utility>" } : null // for std::move
            ));

            CSharpType csWrapperType = CSharpType.FromSymbol(context, item.Type);
            CSharpType csReturnType = CSharpType.FromSymbol(context, method.ReturnType);
            var csParameters = method.Parameters.Select(parameter => (Name: parameter.Name, CallName: parameter.Name, Type: CSharpType.FromSymbol(context, parameter.Type), IsParams: parameter.IsParams));
            var csParametersInterop = csParameters;
            var implementationPointer = new CSharpType(context, InteropTypeKind.Primitive, csWrapperType.Namespaces, csWrapperType.Name + ".ImplementationHandle", csWrapperType.SpecialType, null);

            if (!method.IsStatic)
            {
                if (!item.ImplementationStaticOnly)
                {
                    csParametersInterop = new[]
                    {
                        (Name: "implementation", CallName: "_implementation", Type: implementationPointer, IsParams: false)
                    }.Concat(csParametersInterop);
                }

                csParametersInterop = new[]
                {
                    (Name: "thiz", CallName: "this", Type: csWrapperType, IsParams: false),
                }.Concat(csParametersInterop);
            }

            CSharpType csInteropReturnType = csReturnType.AsInteropTypeReturn();
            CSharpType csOriginalInteropReturnType = csInteropReturnType;
            if (hasStructRewrite)
            {
                csParametersInterop = csParametersInterop.Concat(new[]
                {
                    (Name : "pReturnValue", CallName : "&returnValue", Type : csInteropReturnType.AsPointer(), IsParams : false)
                });
                csInteropReturnType = CSharpType.FromSymbol(context, returnType.Kind == InteropTypeKind.Nullable ? context.Compilation.GetSpecialType(SpecialType.System_Byte) : context.Compilation.GetSpecialType(SpecialType.System_Void));
            }

            // Add a parameter in which to receive an exception from the C++ side.
            CSharpType exceptionPtr = CSharpType.FromSymbol(context, context.Compilation.GetSpecialType(SpecialType.System_IntPtr)).AsPointer();
            csParametersInterop = csParametersInterop.Concat(new[] { (Name: "reinteropException", CallName: "&reinteropException", Type: exceptionPtr, IsParams: false) });

            List<CSharpStatement> csCallStatements = new();
            if (hasStructRewrite)
            {
                csCallStatements.Add(new CSharpVariableDeclaration(
                    null,
                    "returnValue",
                    new CSharpNew(csOriginalInteropReturnType.AsInteropTypeReturn(), [])));
            }

            CSharpExpression? csReturnExpression = null;
            if (!csReturnType.IsVoid)
            {
                if (hasStructRewrite)
                {
                    csReturnExpression = csReturnType.Kind == InteropTypeKind.Nullable
                        ? new CSharpTernary(
                            new CSharpBinary("==", new CSharpIdentifier("result"), new CSharpLiteral("1")),
                            new CSharpIdentifier("returnValue"),
                            new CSharpLiteral("null"))
                        : new CSharpIdentifier("returnValue");
                }
                else
                {
                    csReturnExpression = csReturnType.GetReturnValueConversionFromInteropTypeExpression("result");
                }
            }

            IReadOnlyList<CSharpExpression> csCallArguments = csParametersInterop
                .Where(parameter => parameter.Name != "reinteropException")
                .Select(parameter => parameter.Type.GetConversionToInteropTypeExpression(new CSharpIdentifier(parameter.CallName)))
                .ToArray();

            csCallStatements.AddRange(CSharpInterop.CallNativeFunction(
                context,
                new CSharpIdentifier(name),
                csCallArguments,
                resultType: !csInteropReturnType.IsVoid ? csInteropReturnType : null,
                returnExpression: csReturnExpression));

            string modifiers = CSharpTypeUtility.GetAccessString(method.DeclaredAccessibility);
            string implementationCheck = "";
            if (method.IsStatic)
            {
                modifiers += " static";
                implementationCheck = "Reinterop.ReinteropInitializer.Initialize();";
            }
            else if (!item.ImplementationStaticOnly)
            {
                implementationCheck =
                    $$"""
                    if (this._implementation == null || this._implementation.IsInvalid)
                        throw new NotImplementedException("The native implementation is missing so {{method.Name}} cannot be invoked. This may be caused by a missing call to CreateImplementation in one of your constructors, or it may be that the entire native implementation shared library is missing or out of date.");
                    """;
            }
            else
            {
                implementationCheck = "Reinterop.ReinteropInitializer.Initialize();";
            }

            if (method.IsOverride)
                modifiers += " override";
            else if (method.IsVirtual)
                modifiers += " virtual";

            result.CSharpPartialMethodDefinitions.Methods.Add(new(
                methodDefinition:
                    $$"""
                    {{modifiers}} partial {{csReturnType.GetFullyQualifiedName()}} {{method.Name}}({{string.Join(", ", csParameters.Select(parameter => $"{(parameter.IsParams ? "params " : "")}{parameter.Type.GetFullyQualifiedName()} {parameter.Name}"))}})
                    {
                        unsafe
                        {
                            {{GenerationUtility.JoinAndIndent(new[] { implementationCheck }, "        ")}}
                            {{new[] { CSharpPrinter.Print(csCallStatements) }.JoinAndIndent("        ")}}
                        }
                    }
                    """,
                interopFunctionDeclaration:
                    $$"""
                    [DllImport("{{context.NativeLibraryName}}", CallingConvention=CallingConvention.Cdecl)]
                    private static unsafe extern {{csInteropReturnType.GetFullyQualifiedName()}} {{name}}({{string.Join(", ", csParametersInterop.Select(parameter => parameter.Type.AsInteropTypeParameter().GetFullyQualifiedName() + " " + parameter.Name))}});
                    """));
        }
    }
}