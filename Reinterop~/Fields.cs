using Microsoft.CodeAnalysis;
using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Text.RegularExpressions;

namespace Reinterop
{
    internal class Fields
    {
        public static void Generate(ReinteropGenerationContext context, TypeToGenerate mainItem, TypeToGenerate currentItem, GeneratedResult result)
        {
            if (result.CppDeclaration.Type.Kind == InteropTypeKind.BlittableStruct)
            {
                // For blittable value types, include every field (not just the used ones).
                // But don't generate fields for base classes.
                if (mainItem == currentItem)
                    GenerateEveryField(context, mainItem, result);
            }
            else
            {
                // For other types, generate accessors for the fields we actually need.
                GenerateFieldAccessors(context, mainItem, currentItem, result);
            }
        }

        private static void GenerateEveryField(ReinteropGenerationContext context, TypeToGenerate item, GeneratedResult result)
        {
            ImmutableArray<ISymbol> members = item.Type.GetMembers();
            foreach (ISymbol member in members)
            {
                IFieldSymbol? field = member as IFieldSymbol;
                if (field == null)
                    continue;

                GenerateField(context, item, field, result);
            }
        }

        private static void GenerateField(ReinteropGenerationContext context, TypeToGenerate item, IFieldSymbol field, GeneratedResult result)
        {
            // Skip static fields
            // TODO: Implement these as functions that call into the C#?
            if (field.IsStatic)
                return;
                
            // Skip any fields with an "Ignore" attribute.
            if (field.GetAttributes().Where(attrib => attrib.AttributeClass != null && (attrib.AttributeClass.Name == "IgnoreAttribute")).Any())
                return;

            string fieldName = CSharpTypeUtility.GetFieldName(field);
            bool isPrivate = CSharpTypeUtility.GetFieldIsPrivate(field);

            CppType fieldType = CppType.FromCSharp(context, CSharpType.FromSymbol(context, field.Type));

            result.CppDeclaration.Elements.Add(new(
                Content: $"{fieldType.GetFullyQualifiedName()} {fieldName};",
                IsPrivate: isPrivate,
                TypeDefinitionsReferenced: new[] { fieldType }));
        }

        private static void GenerateFieldAccessors(ReinteropGenerationContext context, TypeToGenerate mainItem, TypeToGenerate currentItem, GeneratedResult result)
        {
            foreach (IFieldSymbol field in currentItem.Fields)
            {
                GenerateSingleFieldAccessors(context, mainItem, field, result);
            }
        }

        private static void GenerateSingleFieldAccessors(ReinteropGenerationContext context, TypeToGenerate item, IFieldSymbol field, GeneratedResult result)
        {
            CSharpType fieldType = CSharpType.FromSymbol(context, field.Type);

            CSharpFunctionCallableFromCpp commonRecipe = new CSharpFunctionCallableFromCpp(context, item.Type)
                .Name(field.Name)
                .Static(field.IsStatic)
                .Member(field);

            CSharpFunctionCallableFromCpp getRecipe = commonRecipe.Clone()
                .ReturnType(fieldType)
                .Body(new CSharpBodyAccessField(field, isGetter: true))
                .BodyMayMutateInstance(false);
            result.InteropFunctions.Add(getRecipe);

            CSharpFunctionCallableFromCpp setRecipe = commonRecipe.Clone()
                .Parameters([new CSharpParameter(fieldType, "value")])
                .Body(new CSharpBodyAccessField(field, isGetter: false));
            result.InteropFunctions.Add(setRecipe);
        }
    }
}
