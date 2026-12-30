using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Concurrent;

namespace Reinterop
{
    /// <summary>
    /// Catches exceptions thrown while running generator pipeline steps and reports them as
    /// compiler diagnostics (including the full call stack) instead of letting an unhandled
    /// exception silently prevent the generator from producing any output.
    /// </summary>
    internal static class GeneratorDiagnostics
    {
        public static readonly DiagnosticDescriptor GeneratorCrashed = new DiagnosticDescriptor(
#pragma warning disable RS2008
            id: "REINTEROP001",
#pragma warning restore RS2008
            title: "Reinterop generator crashed",
            messageFormat: "The Reinterop source generator threw an exception and could not finish generating code: {0}",
            category: "Reinterop",
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor UnsupportedParameterRefKind = new DiagnosticDescriptor(
#pragma warning disable RS2008
            id: "REINTEROP002",
#pragma warning restore RS2008
            title: "Unsupported ref, out, or in parameter",
            messageFormat: "Parameter '{0}' of '{1}' is passed by '{2}', which Reinterop does not support",
            category: "Reinterop",
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor UnsupportedReturnRefKind = new DiagnosticDescriptor(
#pragma warning disable RS2008
            id: "REINTEROP003",
#pragma warning restore RS2008
            title: "Unsupported ref return from a method implemented in C++",
            messageFormat: "'{0}' returns by '{1}', which Reinterop does not support for methods implemented in C++",
            category: "Reinterop",
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor ConfigurationInMultipleFiles = new DiagnosticDescriptor(
#pragma warning disable RS2008
            id: "REINTEROP004",
#pragma warning restore RS2008
            title: "Reinterop configuration properties are defined in more than one file",
            messageFormat: "Reinterop configuration property '{0}' is ignored because it is defined in '{1}', but others are defined in '{2}'. All configuration properties must be defined in a single class.",
            category: "Reinterop",
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        public static readonly DiagnosticDescriptor ConfigurationDefinedMoreThanOnce = new DiagnosticDescriptor(
#pragma warning disable RS2008
            id: "REINTEROP005",
#pragma warning restore RS2008
            title: "Reinterop configuration property is defined more than once",
            messageFormat: "Reinterop configuration property '{0}' is ignored because it is already defined",
            category: "Reinterop",
            defaultSeverity: DiagnosticSeverity.Error,
            isEnabledByDefault: true);

        /// <summary>
        /// Reports a <see cref="UnsupportedParameterRefKind"/> diagnostic for each <c>ref</c> or <c>out</c> parameter,
        /// and for each <c>in</c> parameter unless <paramref name="allowIn"/> is true, because writes through a
        /// reference can't be propagated across the interop boundary. Returns true if any were reported, in which case
        /// the caller should not generate the member.
        /// </summary>
        /// <param name="context">The generation context that collects the diagnostics.</param>
        /// <param name="memberName">The fully-qualified name of the member, for the diagnostic message.</param>
        /// <param name="parameters">The parameters, each with an optional source location to report at.</param>
        /// <param name="allowIn">
        /// True to allow <c>in</c> parameters. This is fine when C++ calls C#, because the method receives a read-only
        /// reference to the value that C++ passed, which behaves just like receiving the value itself.
        /// </param>
        public static bool ReportUnsupportedRefKinds(
            ReinteropGenerationContext context,
            string memberName,
            IEnumerable<(string Name, RefKind RefKind, Location? Location)> parameters,
            bool allowIn)
        {
            bool reported = false;

            foreach (var parameter in parameters)
            {
                if (parameter.RefKind == RefKind.None || (allowIn && parameter.RefKind == RefKind.In))
                    continue;

                // RefKind.In and RefKind.RefReadOnly share a value, so name the parameter modifiers explicitly.
                string refKind = parameter.RefKind switch
                {
                    RefKind.Ref => "ref",
                    RefKind.Out => "out",
                    _ => "in"
                };
                Add(context, Diagnostic.Create(UnsupportedParameterRefKind, LocationOrDefault(context, parameter.Location), parameter.Name, memberName, refKind));
                reported = true;
            }

            return reported;
        }

        /// <summary>
        /// Reports unsupported ref kinds for a method that C# calls and C++ implements, such as a partial method or
        /// a delegate's Invoke. Its parameters must be passed by value, not even by <c>in</c>. It also can't return by
        /// reference, because C++ returns a value but the generated C# implementation would need to return a reference
        /// to it. Returns true if any diagnostics were reported, in which case the caller should not generate the method.
        /// </summary>
        public static bool ReportUnsupportedRefKindsImplementedInCpp(ReinteropGenerationContext context, IMethodSymbol method)
        {
            string memberName = GetMemberName(method);
            bool reported = false;

            if (method.RefKind != RefKind.None)
            {
                string refKind = method.RefKind == RefKind.RefReadOnly ? "ref readonly" : "ref";
                Add(context, Diagnostic.Create(UnsupportedReturnRefKind, LocationOrDefault(context, method.Locations.FirstOrDefault()), memberName, refKind));
                reported = true;
            }

            return ReportUnsupportedRefKinds(context, memberName, method.Parameters.Select(p => (p.Name, p.RefKind, p.Locations.FirstOrDefault())), allowIn: false) || reported;
        }

        /// <summary>
        /// Gets the name used to identify a member in diagnostics, e.g. <c>Namespace.Type.Member</c>.
        /// </summary>
        public static string GetMemberName(ISymbol member)
        {
            return member.ContainingType != null ? $"{member.ContainingType.ToDisplayString()}.{member.Name}" : member.ToDisplayString();
        }

        private static Location LocationOrDefault(ReinteropGenerationContext context, Location? location)
        {
            return location != null && location.IsInSource ? location : context.DiagnosticLocation;
        }

        private static void Add(ReinteropGenerationContext context, Diagnostic diagnostic)
        {
            // The same member can be generated more than once, e.g. a delegate's Invoke is both
            // exposed to C++ and implemented by it. Report each problem only once.
            string message = diagnostic.GetMessage();
            if (!context.Diagnostics.Any(d => d.Id == diagnostic.Id && d.GetMessage() == message))
                context.Diagnostics.Add(diagnostic);
        }

        // Unity's build output parser expects a file/line prefix and silently drops diagnostics
        // reported with Location.None, so callers without a more specific location should use this.
        public static Location GetFallbackLocation(Compilation compilation)
        {
            SyntaxTree? tree = compilation.SyntaxTrees.FirstOrDefault();
            if (tree == null)
                return Location.None;

            return Location.Create(tree, new TextSpan(0, 0));
        }

        // Unity's build output parser also treats each line of output separately and only
        // recognizes lines starting with "path(line,col):", so a multi-line exception message
        // (e.g. one with a stack trace) gets truncated to just its first line. Flatten it to a
        // single line so the full stack trace survives.
        public static string FormatException(Exception ex)
        {
            return ex.ToString().Replace("\r\n", " | ").Replace("\n", " | ");
        }

        // Shared across pipeline steps because Roslyn's incremental generator infrastructure
        // gives most steps no way to report a diagnostic directly; only the terminal
        // RegisterSourceOutput/RegisterImplementationSourceOutput callbacks have a context that can.
        private static readonly ConcurrentQueue<Exception> _caught = new ConcurrentQueue<Exception>();

        /// <summary>
        /// Runs <paramref name="func"/>, catching any exception it throws so the generator
        /// pipeline can keep running. The exception is queued to be reported by the next call
        /// to <see cref="ReportCaughtExceptions"/>.
        /// </summary>
        public static T? Try<T>(Func<T> func)
        {
            try
            {
                return func();
            }
            catch (Exception ex)
            {
                _caught.Enqueue(ex);
                return default;
            }
        }

        /// <summary>
        /// Runs <paramref name="action"/>, catching any exception it throws so the generator
        /// pipeline can keep running. The exception is queued to be reported by the next call
        /// to <see cref="ReportCaughtExceptions"/>.
        /// </summary>
        public static void Try(Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                _caught.Enqueue(ex);
            }
        }

        /// <summary>
        /// Reports any exceptions previously caught by <see cref="Try"/> as compiler errors,
        /// with the exception's full call stack included in the diagnostic message.
        /// </summary>
        public static void ReportCaughtExceptions(Action<Diagnostic> reportDiagnostic)
        {
            while (_caught.TryDequeue(out Exception? ex))
            {
                reportDiagnostic(Diagnostic.Create(GeneratorCrashed, Location.None, FormatException(ex)));
            }
        }
    }
}
