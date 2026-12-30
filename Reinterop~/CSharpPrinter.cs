namespace Reinterop
{
    // The C# mirror of CppPrinter.cs - mechanically renders CSharpStatement/CSharpExpression trees
    // (see CSharpExpression.cs and CSharpStatement.cs) to C# source text. This is the only place that formatting decisions for
    // these nodes are made.
    internal static class CSharpPrinter
    {
        public static string Print(IReadOnlyList<CSharpStatement> statements, string indent = "")
        {
            return statements.Select(Print).JoinAndIndent(indent);
        }

        public static string Print(CSharpStatement statement)
        {
            return statement switch
            {
                CSharpVariableDeclaration { Type: null, Initializer: null } d => throw new InvalidOperationException($"Cannot print a {nameof(CSharpVariableDeclaration)} with both {nameof(d.Type)} and {nameof(d.Initializer)} null"),
                CSharpVariableDeclaration { Initializer: null } d => $"{d.Type.GetFullyQualifiedName()} {d.Name};",
                CSharpVariableDeclaration d => $"{d.Type?.GetFullyQualifiedName() ?? "var"} {d.Name} = {Print(d.Initializer!)};",
                CSharpExpressionStatement e => $"{Print(e.Expression)};",
                CSharpIf i => PrintIf(i),
                CSharpThrow t => $"throw {Print(t.Exception)};",
                CSharpReturn { Value: null } => "return;",
                CSharpReturn r => $"return {Print(r.Value!)};",
                CSharpTryCatch t => PrintTryCatch(t),
                CSharpLocalFunction f => PrintLocalFunction(f),
                _ => throw new NotSupportedException($"Unsupported {nameof(CSharpStatement)}: {statement.GetType().Name}")
            };
        }

        private static string PrintIf(CSharpIf i)
        {
            string condition = $"if ({Print(i.Condition)})";

            // Match the codebase's existing convention of omitting braces around a single-statement body.
            string thenClause = i.Then.Count == 1
                ? condition + Environment.NewLine + "    " + Print(i.Then[0])
                : condition + Environment.NewLine + "{" + Environment.NewLine + "    " + i.Then.Select(Print).JoinAndIndent("    ") + Environment.NewLine + "}";

            if (i.Else == null)
                return thenClause;

            string elseClause = i.Else.Count == 1
                ? "else" + Environment.NewLine + "    " + Print(i.Else[0])
                : "else" + Environment.NewLine + "{" + Environment.NewLine + "    " + i.Else.Select(Print).JoinAndIndent("    ") + Environment.NewLine + "}";

            return thenClause + Environment.NewLine + elseClause;
        }

        private static string PrintTryCatch(CSharpTryCatch t)
        {
            if (t.CatchBody == null && t.FinallyBody == null)
                throw new InvalidOperationException("A try statement must have a catch body, a finally body, or both.");

            string result = PrintBlock("try", t.TryBody);
            if (t.CatchBody != null)
                result += Environment.NewLine + PrintBlock("catch (System.Exception reinteropManagedException)", t.CatchBody);
            if (t.FinallyBody != null)
                result += Environment.NewLine + PrintBlock("finally", t.FinallyBody);
            return result;
        }

        private static string PrintBlock(string header, IReadOnlyList<CSharpStatement> body)
        {
            return header + Environment.NewLine + "{" + Environment.NewLine + "    " + body.Select(Print).JoinAndIndent("    ") + Environment.NewLine + "}";
        }

        private static string PrintLocalFunction(CSharpLocalFunction f)
        {
            string attributes = string.Concat(f.Attributes.Select(attribute => attribute + Environment.NewLine));
            string parameters = string.Join(", ", f.Parameters.Select(p => p.Declaration()));
            string body = f.Body.Select(Print).JoinAndIndent("    ");

            return $"{attributes}static {f.ReturnType.GetFullyQualifiedName()} {f.Name}({parameters})" + Environment.NewLine +
                   "{" + Environment.NewLine + "    " + body + Environment.NewLine + "}";
        }

        public static string Print(CSharpExpression expression)
        {
            return expression switch
            {
                CSharpIdentifier id => id.Name,
                CSharpLiteral literal => literal.Value,
                CSharpCall c => $"{PrintParenthesized(c.Callee)}({string.Join(", ", c.Arguments.Select(Print))})",
                CSharpBinary b => $"{PrintParenthesized(b.Left)} {b.Op} {PrintParenthesized(b.Right)}",
                CSharpUnary u => $"{u.Op}{PrintParenthesized(u.Operand)}",
                CSharpCast c => $"({c.Type.GetFullyQualifiedName()}){PrintParenthesized(c.Expression)}",
                CSharpMemberAccess m => $"{PrintParenthesized(m.Target)}.{m.MemberName}",
                CSharpElementAccess e => $"{PrintParenthesized(e.Target)}[{string.Join(", ", e.Arguments.Select(Print))}]",
                CSharpNew n => $"new {n.Type.GetFullyQualifiedName()}({string.Join(", ", n.Arguments.Select(Print))})",
                CSharpArrayNew n => $"new {n.ElementType.GetFullyQualifiedName()}[{string.Join(", ", n.Dimensions.Select(Print))}]",
                CSharpTernary t => $"{PrintParenthesized(t.Condition)} ? {PrintParenthesized(t.Then)} : {PrintParenthesized(t.Else)}",
                CSharpIs i => $"{PrintParenthesized(i.Expression)} is {i.Type.GetFullyQualifiedName()} {i.CastedVariableName ?? ""}",
                CSharpRefArgument r => $"ref {Print(r.Target)}",
                _ => throw new NotSupportedException($"Unsupported {nameof(CSharpExpression)}: {expression.GetType().Name}")
            };
        }

        public static string PrintParenthesized(CSharpExpression expression)
        {
            // Only parenthesize complex expressions
            return expression switch
            {
                CSharpIdentifier id => Print(id),
                CSharpLiteral literal => Print(literal),
                CSharpMemberAccess access => Print(access),
                CSharpElementAccess access => Print(access),
                CSharpCall call => Print(call),
                _ => $"({Print(expression)})"
            };
        }
    }
}
