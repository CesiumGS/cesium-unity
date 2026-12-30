using Microsoft.CodeAnalysis;

namespace Reinterop
{
    internal class CSharpParameter
    {
        public readonly CSharpType Type;
        public readonly string Name;

        /// <summary>
        /// How the parameter is passed. Parameters that cross the interop boundary can't be passed by
        /// <c>ref</c> or <c>out</c>, because writes to them would be lost, and
        /// <see cref="GeneratorDiagnostics.ReportUnsupportedRefKinds"/> reports a diagnostic for them.
        /// <c>in</c> is allowed when C++ calls C#, but not for methods implemented in C++. Other generated
        /// C#, such as the local function that wraps a body, may pass parameters by reference.
        /// </summary>
        public readonly RefKind RefKind;

        public CSharpParameter(CSharpType type, string name, RefKind refKind = RefKind.None)
        {
            this.Type = type;
            this.Name = name;
            this.RefKind = refKind;
        }

        /// <summary>
        /// Gets the parameter as it appears in a C# parameter list, e.g. <c>ref int x</c>.
        /// </summary>
        public string Declaration()
        {
            string modifier = RefKind switch
            {
                RefKind.Ref => "ref ",
                RefKind.Out => "out ",
                RefKind.In => "in ",
                _ => ""
            };
            return $"{modifier}{Type.GetFullyQualifiedName()} {Name}";
        }
    }
}
