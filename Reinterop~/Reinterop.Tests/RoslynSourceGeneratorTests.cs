using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;

namespace Reinterop.Tests
{
    /// <summary>
    /// Tier 0 tests: run the actual generator (via <see cref="CSharpGeneratorDriver"/>) against
    /// representative input snippets and assert that the resulting compilation has no errors. This
    /// is a broad, cheap safety net proving the generated C# actually compiles, without asserting on
    /// its exact text.
    /// </summary>
    public class RoslynSourceGeneratorTests
    {
        [Test]
        public void PlainMethod()
        {
            AssertGeneratesWithoutErrors(
                """
                using Reinterop;
                using System;

                namespace TestNamespace
                {
                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Console.WriteLine("hi");
                        }
                    }
                }
                """);
        }

        [Test]
        public void ConstructorFieldAndProperty()
        {
            AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public class Foo
                    {
                        public Foo(int initialValue)
                        {
                            Value = initialValue;
                        }

                        public int Value;

                        public int DoubledValue
                        {
                            get { return Value * 2; }
                        }
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Foo foo = new Foo(1);
                            foo.Value = 2;
                            int doubled = foo.DoubledValue;
                        }
                    }
                }
                """);
        }

        [Test]
        public void Enum()
        {
            AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public enum Color
                    {
                        Red,
                        Green,
                        Blue
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Color color = Color.Green;
                        }
                    }
                }
                """);
        }

        [Test]
        public void Inheritance()
        {
            AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public class Base
                    {
                        public virtual int GetValue() { return 1; }
                    }

                    public class Derived : Base
                    {
                        public override int GetValue() { return 2; }
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Derived derived = new Derived();
                            Base baseInstance = derived;
                            int value = baseInstance.GetValue();
                        }
                    }
                }
                """);
        }

        [Test]
        public void NonVoidMethod()
        {
            AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public class Foo
                    {
                        public int GetValue()
                        {
                            return 42;
                        }
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Foo foo = new Foo();
                            int value = foo.GetValue();
                        }
                    }
                }
                """);
        }

        [Test]
        public void VoidPointerReturn()
        {
            AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public static unsafe class Foo
                    {
                        public static void* GetPointer()
                        {
                            return null;
                        }
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public unsafe void ExposeToCPP()
                        {
                            void* pointer = Foo.GetPointer();
                        }
                    }
                }
                """);
        }

        [Test]
        public void EventAddRemove()
        {
            AssertGeneratesWithoutErrors(
                """
                using Reinterop;
                using System;

                namespace TestNamespace
                {
                    public class Foo
                    {
                        public event Action? Changed;

                        public void RaiseChanged()
                        {
                            Changed?.Invoke();
                        }
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Foo foo = new Foo();
                            Action handler = () => { };
                            foo.Changed += handler;
                            foo.Changed -= handler;
                        }
                    }
                }
                """);
        }

        [Test]
        public void NullableBlittableStructField()
        {
            AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public struct Vector2
                    {
                        public float X;
                        public float Y;
                    }

                    public class Foo
                    {
                        public Vector2? Position;
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Foo foo = new Foo();
                            foo.Position = new Vector2();
                            Vector2? p = foo.Position;
                        }
                    }
                }
                """);
        }

        [Test]
        public void NativeMethodWithMultipleNullableParameters()
        {
            AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public struct Point
                    {
                        public int X;
                    }

                    [ReinteropNativeImplementation("TestNamespace::NativeRange", "NativeRange.h", true)]
                    public partial class Range
                    {
                        public static partial void SetBounds(Point? minimum, Point? maximum);
                    }
                }
                """);
        }

        [Test]
        public void MethodTakingNestedBlittableStruct()
        {
            AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public static class Shape
                    {
                        public struct Point
                        {
                            public int X;
                        }

                        public static void SetPosition(Point position) { }
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Shape.SetPosition(default);
                        }
                    }
                }
                """);
        }

        [Test]
        public void NonBlittableStructMethodReturningNullableBlittableStruct()
        {
            AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public struct Point
                    {
                        public int X;
                    }

                    public struct Shape
                    {
                        public string Name;

                        public Point? ResetPosition()
                        {
                            Name = "";
                            return null;
                        }
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Shape shape = default;
                            shape.ResetPosition();
                        }
                    }
                }
                """);
        }

        [Test]
        public void BlittableStructReceiverIsMutatedInPlace()
        {
            string generated = AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public struct Point
                    {
                        public int X;

                        public void Offset(int dx)
                        {
                            X += dx;
                        }
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Point point = default;
                            point.Offset(1);
                        }
                    }
                }
                """);

            Assert.That(generated, Does.Contain("reinterop_Invoke(ref *thiz"));
        }

        [Test]
        public void ExposedMethodWithByRefParametersReportsUnsupported()
        {
            Diagnostic[] errors = GenerateAndGetErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public class Foo
                    {
                        public Foo() {}
                        public Foo(ref int x) {}
                        public void Swap(ref int a, out int b) { b = a; }
                        public int Plain(int value) => value;
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Foo foo = new Foo();
                            int a = 0;
                            Foo other = new Foo(ref a);
                            foo.Swap(ref a, out int b);
                            foo.Plain(a);
                        }
                    }
                }
                """);

            Assert.That(errors.Select(e => e.Id), Is.All.EqualTo("REINTEROP002"), FormatDiagnostics(errors));
            Assert.That(errors.Select(e => e.GetMessage()), Is.EquivalentTo(new[]
            {
                "Parameter 'a' of 'TestNamespace.Foo.Swap' is passed by 'ref', which Reinterop does not support",
                "Parameter 'b' of 'TestNamespace.Foo.Swap' is passed by 'out', which Reinterop does not support",
                "Parameter 'x' of 'TestNamespace.Foo..ctor' is passed by 'ref', which Reinterop does not support",
            }));
            Assert.That(errors.Select(e => e.Location.SourceTree?.GetText().ToString(e.Location.SourceSpan)), Is.All.EqualTo("ExposeToCPP"));
        }

        [Test]
        public void ExposedMembersWithRefReturnsReturnCopies()
        {
            // C++ receives a copy of the referenced value. Unity.Mathematics matrix indexers rely on this.
            string generated = AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public struct Matrix
                    {
                        private static int s_column;
                        public int A;
                        public ref int this[int index] => ref s_column;
                    }

                    public class Foo
                    {
                        private int _value;
                        public ref int GetRef() => ref _value;
                        public ref readonly int GetReadOnly() => ref _value;
                        public ref int Value => ref _value;
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Matrix matrix = new Matrix();
                            int column = matrix[0];
                            Foo foo = new Foo();
                            int a = foo.GetRef();
                            int b = foo.GetReadOnly();
                            int c = foo.Value;
                        }
                    }
                }
                """);

            Assert.That(generated, Does.Contain("static System.Int32 reinterop_Invoke(ref TestNamespace.Matrix thiz, System.Int32 index)"));
        }

        [Test]
        public void ExposedMethodsWithInParametersAreGenerated()
        {
            string generated = AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public struct Point
                    {
                        public double X;
                        public double Y;
                    }

                    public class Foo
                    {
                        public static double Sum(in Point point, in int offset) => point.X + point.Y + offset;
                    }

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public void ExposeToCPP()
                        {
                            Point point = new Point();
                            double sum = Foo.Sum(point, 1);
                        }
                    }
                }
                """);

            Assert.That(generated, Does.Contain("static System.Double reinterop_Invoke(in TestNamespace.Point point, in System.Int32 offset)"));
        }

        [Test]
        public void NativeMethodWithByRefParameterReportsUnsupported()
        {
            Diagnostic[] errors = GenerateAndGetErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    [ReinteropNativeImplementation("TestNamespace::NativeCounter", "NativeCounter.h", true)]
                    public partial class Counter
                    {
                        public static partial void Increment(ref int value);
                        public static partial void Read(in int input);
                        public static partial ref int GetRef();
                        public static partial int Get();
                    }
                }
                """);

            Assert.That(errors.Select(e => e.Id), Is.EquivalentTo(new[] { "REINTEROP002", "REINTEROP002", "REINTEROP003", "CS8795", "CS8795", "CS8795" }), FormatDiagnostics(errors));
            Assert.That(errors.Select(e => e.Location.SourceTree?.FilePath), Is.All.Empty, "No error should point into generated code.");
            Assert.That(errors.Where(e => e.Id == "REINTEROP002").Select(e => e.GetMessage()), Does.Contain("Parameter 'input' of 'TestNamespace.Counter.Read' is passed by 'in', which Reinterop does not support"));
            Diagnostic unsupported = errors.Single(e => e.Id == "REINTEROP002" && e.GetMessage().Contains("'value'"));
            Assert.That(unsupported.GetMessage(), Is.EqualTo("Parameter 'value' of 'TestNamespace.Counter.Increment' is passed by 'ref', which Reinterop does not support"));
            Assert.That(unsupported.Location.SourceTree?.GetText().ToString(unsupported.Location.SourceSpan), Is.EqualTo("value"));
            Diagnostic refReturn = errors.Single(e => e.Id == "REINTEROP003");
            Assert.That(refReturn.GetMessage(), Is.EqualTo("'TestNamespace.Counter.GetRef' returns by 'ref', which Reinterop does not support for methods implemented in C++"));
            Assert.That(refReturn.Location.SourceTree?.GetText().ToString(refReturn.Location.SourceSpan), Is.EqualTo("GetRef"));
        }

        [Test]
        public void DelegateWithByRefParameterReportsUnsupported()
        {
            Diagnostic[] errors = GenerateAndGetErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    public delegate void Adjust(ref int value);
                    public delegate ref int Getter();

                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        private static int s_value;

                        public void ExposeToCPP()
                        {
                            Adjust adjust = new Adjust((ref int value) => {});
                            Getter getter = new Getter(() => ref s_value);
                        }
                    }
                }
                """);

            Assert.That(errors.Select(e => (e.Id, e.GetMessage(), e.Location.SourceTree?.GetText().ToString(e.Location.SourceSpan))), Is.EquivalentTo(new[]
            {
                ("REINTEROP002", "Parameter 'value' of 'TestNamespace.Adjust.Invoke' is passed by 'ref', which Reinterop does not support", "value"),
                ("REINTEROP003", "'TestNamespace.Getter.Invoke' returns by 'ref', which Reinterop does not support for methods implemented in C++", "Getter"),
            }), FormatDiagnostics(errors));
        }

        [Test]
        public void EveryConfigurationConflictIsReported()
        {
            Diagnostic[] errors = GenerateAndGetErrors(new[]
            {
                (Path: "First.cs", Source:
                """
                using Reinterop;

                namespace TestNamespace
                {
                    [Reinterop]
                    internal class ConfigureReinterop
                    {
                        public const string BaseNamespace = "DotNet";

                        public void ExposeToCPP()
                        {
                        }
                    }

                    [Reinterop]
                    internal class MoreConfiguration
                    {
                        public const string BaseNamespace = "Other";
                    }
                }
                """),
                (Path: "Second.cs", Source:
                """
                using Reinterop;

                namespace TestNamespace
                {
                    [Reinterop]
                    internal class ConfigureElsewhere
                    {
                        public const string NativeLibraryName = "Other";
                    }
                }
                """),
            });

            Assert.That(errors.Select(e => (e.Id, e.GetMessage(), e.Location.SourceTree?.FilePath)), Is.EquivalentTo(new[]
            {
                ("REINTEROP005", "Reinterop configuration property 'BaseNamespace' is ignored because it is already defined", "First.cs"),
                ("REINTEROP004", "Reinterop configuration property 'NativeLibraryName' is ignored because it is defined in 'Second.cs', but others are defined in 'First.cs'. All configuration properties must be defined in a single class.", "Second.cs"),
            }), FormatDiagnostics(errors));
        }

        [Test]
        public void NativeImplementationStaticOnlyCanBeAConstant()
        {
            string generated = AssertGeneratesWithoutErrors(
                """
                using Reinterop;

                namespace TestNamespace
                {
                    [ReinteropNativeImplementation("TestNamespace::NativeCounter", "NativeCounter.h", Counter.StaticOnly)]
                    public partial class Counter
                    {
                        public const bool StaticOnly = false;

                        public partial void Increment();
                    }
                }
                """);

            Assert.That(generated, Does.Contain("CreateImplementation"));
        }

        private static string FormatDiagnostics(IEnumerable<Diagnostic> diagnostics)
        {
            return string.Join(Environment.NewLine, diagnostics.Select(e => e.ToString()));
        }

        private static string AssertGeneratesWithoutErrors(string source)
        {
            string generated = "";
            Diagnostic[] errors = GenerateAndGetErrors(source, s => generated = s);
            Assert.That(errors, Is.Empty, FormatDiagnostics(errors));
            return generated;
        }

        private static Diagnostic[] GenerateAndGetErrors(string source, Action<string>? receiveGeneratedSource = null)
        {
            return GenerateAndGetErrors(new[] { (Path: "", Source: source) }, receiveGeneratedSource);
        }

        private static Diagnostic[] GenerateAndGetErrors(IEnumerable<(string Path, string Source)> sources, Action<string>? receiveGeneratedSource = null)
        {
            // Reinterop writes generated C++ files as a side effect of running - redirect them to a
            // throwaway temp directory instead of wherever the test process happens to be running
            // from, and clean it up afterward regardless of outcome.
            string cppOutputPath = Path.Combine(Path.GetTempPath(), "ReinteropTests", Guid.NewGuid().ToString());
            // Mirrors the `-generatedfilesout` csc.exe switch: dump the generated C# (from
            // GeneratorDriverRunResult, the API equivalent of that switch) to disk so it can be
            // inspected - e.g. by breakpointing before the `finally` block below deletes it.
            string csOutputPath = Path.Combine(Path.GetTempPath(), "ReinteropTests", Guid.NewGuid().ToString());
            try
            {
                CSharpCompilation compilation = GenerationTestHelper.CreateCompilation(sources);

                GeneratorDriver driver = CSharpGeneratorDriver.Create(
                    new ISourceGenerator[] { new RoslynSourceGenerator() },
                    parseOptions: GenerationTestHelper.ParseOptions,
                    optionsProvider: new TestAnalyzerConfigOptionsProvider(cppOutputPath));
                driver = driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation updatedCompilation, out ImmutableArray<Diagnostic> generatorDiagnostics);

                GeneratorDriverRunResult runResult = driver.GetRunResult();
                Directory.CreateDirectory(csOutputPath);
                foreach (GeneratedSourceResult generatedSource in runResult.Results.SelectMany(r => r.GeneratedSources))
                    File.WriteAllText(Path.Combine(csOutputPath, generatedSource.HintName), generatedSource.SourceText.ToString());

                receiveGeneratedSource?.Invoke(string.Join(Environment.NewLine, runResult.Results.SelectMany(r => r.GeneratedSources).Select(s => s.SourceText.ToString())));

                return generatorDiagnostics
                    .Concat(updatedCompilation.GetDiagnostics())
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .ToArray();
            }
            finally
            {
                if (Directory.Exists(cppOutputPath))
                    Directory.Delete(cppOutputPath, recursive: true);
                if (Directory.Exists(csOutputPath))
                    Directory.Delete(csOutputPath, recursive: true);
            }
        }

        private class TestAnalyzerConfigOptionsProvider : Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptionsProvider
        {
            public TestAnalyzerConfigOptionsProvider(string cppOutputPath)
            {
                GlobalOptions = new TestAnalyzerConfigOptions(cppOutputPath);
            }

            public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GlobalOptions { get; }

            public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GetOptions(SyntaxTree tree) => GlobalOptions;

            public override Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions GetOptions(AdditionalText textFile) => GlobalOptions;
        }

        private class TestAnalyzerConfigOptions : Microsoft.CodeAnalysis.Diagnostics.AnalyzerConfigOptions
        {
            private readonly string _cppOutputPath;

            public TestAnalyzerConfigOptions(string cppOutputPath)
            {
                _cppOutputPath = cppOutputPath;
            }

            public override bool TryGetValue(string key, out string value)
            {
                if (key == "cpp_output_path")
                {
                    value = _cppOutputPath;
                    return true;
                }

                value = null!;
                return false;
            }
        }
    }
}
