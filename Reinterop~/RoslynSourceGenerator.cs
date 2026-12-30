using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;
using System.Diagnostics;

namespace Reinterop
{
    /// <summary>
    /// The main entry point for the Roslyn (C# compiler) source generator. This class is instantiated by the compiler,
    /// and its Initialize and Execute methods are called to generate code.
    /// </summary>
    [Generator]
    internal class RoslynSourceGenerator : ISourceGenerator
    {
        public void Initialize(GeneratorInitializationContext context)
        {
            // Uncomment the following to launch the debugger at the start of code generation.
            // This is useful for debugging the source generator itself, but unfortunately it only works on Windows.
            // if (!Debugger.IsAttached)
            // {
            //    Debugger.Launch();
            // }

            context.RegisterForSyntaxNotifications(() => new ReinteropSyntaxReceiver());
        }

        public void Execute(GeneratorExecutionContext context)
        {
            ReinteropSyntaxReceiver receiver = (ReinteropSyntaxReceiver)context.SyntaxReceiver!;

            foreach (Diagnostic diagnostic in receiver.Diagnostics)
                context.ReportDiagnostic(diagnostic);

            if (receiver.Crashes.Count > 0)
            {
                foreach (var (exception, location) in receiver.Crashes)
                    context.ReportDiagnostic(Diagnostic.Create(GeneratorDiagnostics.GeneratorCrashed, location, GeneratorDiagnostics.FormatException(exception)));
                return;
            }

            // Don't generate any support code if there's nothing real to generate.
            if (receiver.ClassesImplementedInCpp.Count == 0 && receiver.ExposeToCppMethods.Count == 0)
                return;

            // Uncomment this to wait for a debugger to attach before generating code. This is useful for debugging the source generator itself.
            // while (!Debugger.IsAttached)
            // {
            //     Thread.Sleep(100);
            // }

            try
            {
                ExecuteCore(context, receiver);
            }
            catch (Exception ex)
            {
                Location location = GeneratorDiagnostics.GetFallbackLocation(context.Compilation);
                context.ReportDiagnostic(Diagnostic.Create(GeneratorDiagnostics.GeneratorCrashed, location, GeneratorDiagnostics.FormatException(ex)));
            }
        }

        private void ExecuteCore(GeneratorExecutionContext context, ReinteropSyntaxReceiver receiver)
        {
            // Generate the support code that is always needed, regardless of what the user has written.
            CSharpReinteropAttribute.Generate(context);
            CSharpReinteropNativeImplementationAttribute.Generate(context);
            CSharpObjectHandleUtility.Generate(context);
            CSharpReinteropException.Generate(context);

            // Create a new Compilation with the ObjectHandleUtility and ReinteropException created above.
            CSharpParseOptions options = (CSharpParseOptions)((CSharpCompilation)context.Compilation).SyntaxTrees[0].Options;
            Compilation compilation = context.Compilation.AddSyntaxTrees(
                CSharpSyntaxTree.ParseText(SourceText.From(CSharpObjectHandleUtility.Source), options),
                CSharpSyntaxTree.ParseText(SourceText.From(CSharpReinteropException.Source), options)
            );

            // Add ExposeToCPP methods from the types we just generated to the receiver.
            // These didn't exist yet when the receiver explored the code.
            receiver.AddExposeToCppMethodsFromType(compilation, "Reinterop.ObjectHandleUtility");
            receiver.AddExposeToCppMethodsFromType(compilation, "Reinterop.ReinteropException");

            // Resolve the configuration properties from the receiver's Properties dictionary.
            // This is what allows Reinterop to be configured with fields like `CppOutputPath` and `NativeLibraryName`
            // defined alongside the main ExposeToCPP method.
            Dictionary<string, object> properties = new Dictionary<string, object>();
            foreach (var property in receiver.Properties)
            {
                string name = property.Key;
                ExpressionSyntax expression = property.Value;

                SemanticModel semanticModel = compilation.GetSemanticModel(expression.SyntaxTree);
                Optional<object?> value = semanticModel.GetConstantValue(expression);
                if (value.HasValue && value.Value != null)
                {
                    properties.Add(name, value.Value);
                }
            }

            ReinteropGenerationContext reinteropContext = CreateReinteropContext(context.AnalyzerConfigOptions, receiver.PropertiesPath, properties, compilation);
            reinteropContext.DiagnosticLocation = receiver.ExposeToCppMethods.Select(method => method.Identifier.GetLocation()).FirstOrDefault()
                ?? GeneratorDiagnostics.GetFallbackLocation(compilation);

            List<IEnumerable<TypeToGenerate>> typesToGenerate = new List<IEnumerable<TypeToGenerate>>();

            // Determine what the ExposeToCpp methods tell us about which types and members need to be generated.
            foreach (MethodDeclarationSyntax exposeMethod in receiver.ExposeToCppMethods)
            {
                SemanticModel semanticModel = compilation.GetSemanticModel(exposeMethod.SyntaxTree);
                ExposeToCppSyntaxWalker walker = new ExposeToCppSyntaxWalker(reinteropContext, semanticModel);
                walker.Visit(exposeMethod);
                typesToGenerate.Add(walker.GenerationItems.Values);
            }

            // Give custom generators a chance to add dependencies.
            foreach (ICustomGenerator customGenerator in reinteropContext.CustomGenerators)
            {
                IEnumerable<TypeToGenerate> dependencies = customGenerator.GetDependencies(reinteropContext);
                typesToGenerate.Add(dependencies);
            }

            // Determine which classes are marked as being implemented in C++ and gather their implementation details.
            // Also add these to the list of types to generate.
            foreach (AttributeSyntax attributeSyntax in receiver.ClassesImplementedInCpp)
            {
                var args = attributeSyntax.ArgumentList!.Arguments;
                if (args.Count < 2)
                    // TODO: report insufficient arguments. Can this even happen?
                    continue;

                var classSyntax = attributeSyntax.Parent?.Parent as ClassDeclarationSyntax;
                if (classSyntax == null)
                    continue;

                var implClassName = (args[0]?.Expression as LiteralExpressionSyntax)?.Token.ValueText;
                var implHeaderName = (args[1]?.Expression as LiteralExpressionSyntax)?.Token.ValueText;

                // A C# class that is meant to be implemented in C++.
                SemanticModel semanticModel = compilation.GetSemanticModel(attributeSyntax.SyntaxTree);

                // The compiler ensures this is a constant bool, so anything other than true is the default, false.
                bool implStaticOnly = args.Count > 2 && semanticModel.GetConstantValue(args[2].Expression) is { HasValue: true, Value: true };
                ITypeSymbol? type = semanticModel.GetDeclaredSymbol(classSyntax) as ITypeSymbol;

                ExposeToCppSyntaxWalker walker = new ExposeToCppSyntaxWalker(reinteropContext, semanticModel);

                if (type != null)
                {
                    TypeToGenerate item = walker.AddType(type);

                    item.ImplementationClassName = implClassName;
                    item.ImplementationHeaderName = implHeaderName;

                    item.ImplementationStaticOnly = implStaticOnly;

                    foreach (MemberDeclarationSyntax memberSyntax in classSyntax.Members)
                    {
                        MethodDeclarationSyntax? methodSyntax = memberSyntax as MethodDeclarationSyntax;
                        if (methodSyntax == null)
                            continue;

                        if (methodSyntax.Modifiers.IndexOf(Microsoft.CodeAnalysis.CSharp.SyntaxKind.PartialKeyword) >= 0)
                        {
                            IMethodSymbol? symbol = semanticModel.GetDeclaredSymbol(methodSyntax) as IMethodSymbol;
                            if (symbol != null)
                            {
                                walker.AddType(symbol.ReturnType);

                                foreach (IParameterSymbol parameter in symbol.Parameters)
                                {
                                    walker.AddType(parameter.Type);
                                }

                                item.MethodsImplementedInCpp.Add(symbol);
                            }
                        }
                    }
                }

                typesToGenerate.Add(walker.GenerationItems.Values);
            }

            // Create a unique entry for each type
            var typeDictionary = TypeToGenerate.Combine(typesToGenerate);

            // Link the types together by setting their <see cref="TypeToGenerate.BaseClass"/>
            // and <see cref="TypeToGenerate.Interfaces"/> properties.
            foreach (TypeToGenerate item in typeDictionary.Values)
            {
                InheritanceChainer.Chain(item, typeDictionary);
            }

            // Generate code (in memory) for each type.
            List<GeneratedResult> generatedResults = new List<GeneratedResult>();
            foreach (TypeToGenerate item in typeDictionary.Values)
            {
                GeneratedResult? result = ReinteropCodeGenerator.GenerateType(reinteropContext, item);
                if (result != null)
                    generatedResults.Add(result);
            }

            foreach (Diagnostic diagnostic in reinteropContext.Diagnostics)
                context.ReportDiagnostic(diagnostic);

            // Write the C++ source files to disk.
            IEnumerable<CppSourceFile> sourceFiles = ReinteropCodeGenerator.DistributeToSourceFiles(reinteropContext, generatedResults);
            foreach (CppSourceFile sourceFile in sourceFiles)
            {
                sourceFile.Write(reinteropContext);
            }

            // Add the C# code to the current Roslyn compilation.
            ReinteropCodeGenerator.WriteCSharpCode(context, reinteropContext, generatedResults);
        }

        private static readonly string[] ConfigurationPropertyNames = { "CppOutputPath", "BaseNamespace", "NativeLibraryName", "NonBlittableTypes" };

        private ReinteropGenerationContext CreateReinteropContext(AnalyzerConfigOptionsProvider options, string? propertiesPath, IDictionary<string, object> properties, Compilation compilation)
        {
            Dictionary<string, object> mergedProperties = new Dictionary<string, object>(properties);

            ReinteropGenerationContext context = new ReinteropGenerationContext(compilation);

            string? baseDir;
            if (!options.GlobalOptions.TryGetValue("build_property.projectdir", out baseDir))
            {
                // Use the directory of the file containing the properties as the base path.
                if (propertiesPath != null)
                    baseDir = Path.GetDirectoryName(propertiesPath);
                else
                    baseDir = "";
            }

            string? cppOutputPath;
            if (options.GlobalOptions.TryGetValue("cpp_output_path", out cppOutputPath))
                mergedProperties["CppOutputPath"] = cppOutputPath;
                
            string? baseNamespace;
            if (options.GlobalOptions.TryGetValue("base_namespace", out baseNamespace))
                mergedProperties["BaseNamespace"] = baseNamespace;

            string? nativeLibraryName;
            if (options.GlobalOptions.TryGetValue("native_library_name", out nativeLibraryName))
                mergedProperties["NativeLibraryName"] = nativeLibraryName;

            string? nonBlittableTypes;
            if (options.GlobalOptions.TryGetValue("non_blittable_types", out nonBlittableTypes))
                mergedProperties["NonBlittableTypes"] = nonBlittableTypes;

            object? value;

            if (mergedProperties.TryGetValue("CppOutputPath", out value))
                cppOutputPath = value.ToString();
            else
                cppOutputPath = "generated";

            if (mergedProperties.TryGetValue("BaseNamespace", out value))
                baseNamespace = value.ToString();
            else
                baseNamespace = "DotNet";

            if (mergedProperties.TryGetValue("NativeLibraryName", out value))
                nativeLibraryName = value.ToString();
            else
                nativeLibraryName = "ReinteropNative";

            if (mergedProperties.TryGetValue("NonBlittableTypes", out value))
                nonBlittableTypes = value.ToString();
            else
                nonBlittableTypes = "";

            context.OutputDirectory = Path.GetFullPath(Path.Combine(baseDir, cppOutputPath));
            context.BaseNamespace = baseNamespace;
            context.NativeLibraryName = nativeLibraryName;
            context.NonBlittableTypes.UnionWith(nonBlittableTypes.Split(',').Select(t => t.Trim()));

            context.CustomGenerators.Add(new CustomStringGenerator());
            context.CustomGenerators.Add(new CustomDelegateGenerator());
            context.CustomGenerators.Add(new CustomArrayGenerator());
            
            return context;
        }

        private static string? GetAttributeName(AttributeSyntax attribute)
        {
            NameSyntax? name = attribute.Name;
            SimpleNameSyntax? simpleName = name as SimpleNameSyntax;
            if (simpleName != null)
                return simpleName.Identifier.Text;

            QualifiedNameSyntax? qualifiedName = name as QualifiedNameSyntax;
            if (qualifiedName != null)
                return qualifiedName.Right.Identifier.Text;

            return null;
        }

        /// <summary>
        /// A Roslyn syntax receiver, registered with `RegisterForSyntaxNotifications` in <see cref="Initialize"/>.
        /// </summary>
        /// <remarks>
        /// <para>
        /// Roslyn invokes this class's <see cref="OnVisitSyntaxNode"/> for _every_ syntax node that it compiles.
        /// At this stage in the process, we (and Roslyn) don't have semantic information. We might see
        /// an identifier, for example, but we don't know what it refers to.
        /// </para>
        /// <para>
        /// Our approach here is to look for syntax nodes which are C# attributes named `[Reinterop]` or
        /// `[ReinteropNativeImplementation]`. We ignore everything else. When we find an attribute we care about,
        /// we walk up the syntax tree to find the class it's attached to.
        /// </para>
        /// <para>
        /// Classes decorated with `[ReinteropNativeImplementation]` are added to <see cref="ClassesImplementedInCpp"/>.
        /// </para>
        /// <para>
        /// Classes decorated with `[Reinterop]` are scanned for methods named "ExposeToCPP", which are added to
        /// <see cref="ExposeToCppMethods"/>. We also look for fields with a name found in
        /// <see cref="ConfigurationPropertyNames"/> and add them to <see cref="Properties"/>. These properties
        /// are used to configure the behavior of Reinterop. Finally, we note the path of the file containing the
        /// properties, so that we can resolve property paths relative to the file that contains them.
        /// </para>
        /// <para>
        /// That is all we do at this stage. The actual code generation happens later, after the semantic meaning
        /// of the code has been resolved.
        /// </para>
        /// </remarks>
        private class ReinteropSyntaxReceiver : ISyntaxReceiver
        {
            public readonly List<MethodDeclarationSyntax> ExposeToCppMethods = new List<MethodDeclarationSyntax>();
            public readonly List<AttributeSyntax> ClassesImplementedInCpp = new List<AttributeSyntax>();
            public readonly Dictionary<string, ExpressionSyntax> Properties = new Dictionary<string, ExpressionSyntax>();
            public string? PropertiesPath = null;

            // Problems with the user's configuration. These are reported by Execute, which, unlike
            // this receiver, has a way to report diagnostics.
            public readonly List<Diagnostic> Diagnostics = new List<Diagnostic>();

            // Roslyn calls OnVisitSyntaxNode directly, outside of Execute's try/catch, so an
            // exception here would otherwise be lost. Capture each one and let Execute report them.
            public readonly List<(Exception Exception, Location Location)> Crashes = new List<(Exception, Location)>();

            public void OnVisitSyntaxNode(SyntaxNode syntaxNode)
            {
                try
                {
                    OnVisitSyntaxNodeCore(syntaxNode);
                }
                catch (Exception ex)
                {
                    Crashes.Add((ex, syntaxNode.GetLocation()));
                }
            }

            private void OnVisitSyntaxNodeCore(SyntaxNode syntaxNode)
            {
                var attributeNode = syntaxNode as AttributeSyntax;
                if (attributeNode == null)
                    return;

                string? attributeName = GetAttributeName(attributeNode);
                if (attributeName != "Reinterop" &&
                    attributeName != "ReinteropAttribute" &&
                    attributeName != "ReinteropNativeImplementation" &&
                    attributeName != "ReinteropNativeImplementationAttribute")
                {
                    return;
                }

                var classSyntax = attributeNode.Parent?.Parent as ClassDeclarationSyntax;
                if (classSyntax == null)
                    return;

                if (attributeName == "Reinterop" || attributeName == "ReinteropAttribute")
                {
                    // A C# class containing a method that identifies what types, methods, properties, etc. should be accessible from C++.
                    foreach (MemberDeclarationSyntax memberSyntax in classSyntax.Members)
                    {
                        // Fields may be configuration properties, store them to be resolved later.
                        FieldDeclarationSyntax? fieldSyntax = memberSyntax as FieldDeclarationSyntax;
                        if (fieldSyntax != null)
                        {
                            foreach (var variable in fieldSyntax.Declaration.Variables)
                            {
                                string name = variable.Identifier.Text;
                                if (Array.IndexOf(ConfigurationPropertyNames, name) < 0)
                                    continue;

                                ExpressionSyntax? expression = variable.Initializer?.Value;
                                if (expression == null)
                                    continue;

                                string path = expression.SyntaxTree.FilePath;
                                if (PropertiesPath != null && PropertiesPath != path)
                                {
                                    Diagnostics.Add(Diagnostic.Create(GeneratorDiagnostics.ConfigurationInMultipleFiles, variable.Identifier.GetLocation(), name, path, PropertiesPath));
                                    continue;
                                }

                                if (Properties.ContainsKey(name))
                                {
                                    Diagnostics.Add(Diagnostic.Create(GeneratorDiagnostics.ConfigurationDefinedMoreThanOnce, variable.Identifier.GetLocation(), name));
                                    continue;
                                }

                                PropertiesPath = path;
                                Properties.Add(name, expression);
                            }
                        }

                        MethodDeclarationSyntax? methodSyntax = memberSyntax as MethodDeclarationSyntax;
                        if (methodSyntax == null)
                            continue;

                        if (string.Equals(methodSyntax.Identifier.Text, "ExposeToCPP", StringComparison.InvariantCultureIgnoreCase))
                            ExposeToCppMethods.Add(methodSyntax);
                    }
                }
                else if (attributeName == "ReinteropNativeImplementation" || attributeName == "ReinteropNativeImplementationAttribute")
                {
                    // A class with partial methods intended to be implemented in C++.
                    ClassesImplementedInCpp.Add(attributeNode);
                }
            }

            /// <summary>
            /// Checks the given type for a method named "ExposeToCPP" and adds it to <see cref="ExposeToCppMethods"/>
            /// if found.
            /// </summary>
            /// <param name="compilation">The compilation in which to resolve the type name.</param>
            /// <param name="typeName">The fully qualified name of the type to check for the "ExposeToCPP" method.</param>
            public void AddExposeToCppMethodsFromType(Compilation compilation, string typeName)
            {
                INamedTypeSymbol? objectHandleUtilityType = compilation.GetTypeByMetadataName(typeName);
                if (objectHandleUtilityType != null)
                {
                    var exposeToCpp = CSharpTypeUtility.FindMembers(objectHandleUtilityType, "ExposeToCPP");
                    foreach (ISymbol symbol in exposeToCpp)
                    {
                        IMethodSymbol? method = symbol as IMethodSymbol;
                        if (method == null)
                            continue;

                        foreach (var reference in method.DeclaringSyntaxReferences)
                        {
                            if (reference.GetSyntax() is MethodDeclarationSyntax methodDeclaration)
                            {
                                this.ExposeToCppMethods.Add(methodDeclaration);
                            }
                        }
                    }
                }
            }
        }
    }
}
