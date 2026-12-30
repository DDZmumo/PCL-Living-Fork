// SPDX-License-Identifier: MPL-2.0
using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;

// Decode signatures, including locally defined types and nested generic arguments.
// AssemblyRef alone cannot detect a presentation contract compiled into the product.
internal sealed class TypeNames(MetadataReader reader) : ISignatureTypeProvider<string, object?> {
    public string Name(EntityHandle handle) => handle.IsNil ? "" : handle.Kind switch {
        HandleKind.TypeDefinition => GetTypeFromDefinition(reader, (TypeDefinitionHandle)handle, 0),
        HandleKind.TypeReference => GetTypeFromReference(reader, (TypeReferenceHandle)handle, 0),
        HandleKind.TypeSpecification => GetTypeFromSpecification(reader, null, (TypeSpecificationHandle)handle, 0),
        _ => throw new BadImageFormatException(handle.Kind.ToString())
    };

    private string Qualified(StringHandle ns, StringHandle name, EntityHandle parent) {
        if (!parent.IsNil) return Name(parent) + "+" + reader.GetString(name);
        return ns.IsNil ? reader.GetString(name) : reader.GetString(ns) + "." + reader.GetString(name);
    }

    public string GetTypeFromDefinition(MetadataReader metadata, TypeDefinitionHandle handle, byte kind) {
        var type = metadata.GetTypeDefinition(handle);
        return Qualified(type.Namespace, type.Name, type.GetDeclaringType());
    }

    public string GetTypeFromReference(MetadataReader metadata, TypeReferenceHandle handle, byte kind) {
        var type = metadata.GetTypeReference(handle);
        return Qualified(type.Namespace, type.Name, type.ResolutionScope.Kind == HandleKind.TypeReference ? type.ResolutionScope : default);
    }

    private bool Visible(TypeDefinition type) => (type.Attributes & TypeAttributes.VisibilityMask) switch {
        TypeAttributes.Public => true,
        TypeAttributes.NestedPublic or TypeAttributes.NestedFamily or TypeAttributes.NestedFamORAssem =>
            Visible(reader.GetTypeDefinition(type.GetDeclaringType())),
        _ => false
    };

    private IEnumerable<string> Constraints(GenericParameterHandleCollection parameters) =>
        parameters.SelectMany(h => reader.GetGenericParameter(h).GetConstraints())
                  .Select(h => Name(reader.GetGenericParameterConstraint(h).Type));

    public IEnumerable<string> PublicApi() {
        foreach (var handle in reader.TypeDefinitions) {
            var type = reader.GetTypeDefinition(handle);
            if (!Visible(type)) continue;
            string owner = Name(handle);
            var bases = type.GetInterfaceImplementations().Select(h => Name(reader.GetInterfaceImplementation(h).Interface))
                .Append(Name(type.BaseType)).Concat(Constraints(type.GetGenericParameters()));
            yield return owner + " : " + string.Join(' ', bases);
            foreach (var fieldHandle in type.GetFields()) {
                var field = reader.GetFieldDefinition(fieldHandle);
                if ((field.Attributes & FieldAttributes.FieldAccessMask) is FieldAttributes.Public or FieldAttributes.Family or FieldAttributes.FamORAssem)
                    yield return owner + "::" + reader.GetString(field.Name) + " " + field.DecodeSignature(this, null);
            }
            // Includes constructors, delegate Invoke, and property/indexer/event accessors.
            foreach (var methodHandle in type.GetMethods()) {
                var method = reader.GetMethodDefinition(methodHandle);
                if ((method.Attributes & MethodAttributes.MemberAccessMask) is not
                        (MethodAttributes.Public or MethodAttributes.Family or MethodAttributes.FamORAssem)) continue;
                string signature = Method(method.DecodeSignature(this, null));
                yield return owner + "::" + reader.GetString(method.Name) + signature + " " +
                    string.Join(' ', Constraints(method.GetGenericParameters()));
            }
        }
    }

    private static string Method(MethodSignature<string> method) => "(" + string.Join(',', method.ParameterTypes) + ") " + method.ReturnType;
    public string GetTypeFromSpecification(MetadataReader metadata, object? context, TypeSpecificationHandle handle, byte kind) =>
        metadata.GetTypeSpecification(handle).DecodeSignature(this, context);
    public string GetArrayType(string type, ArrayShape shape) => type + "[" + new string(',', shape.Rank - 1) + "]";
    public string GetByReferenceType(string type) => type + "&";
    public string GetFunctionPointerType(MethodSignature<string> signature) => "fn" + Method(signature);
    public string GetGenericInstantiation(string type, ImmutableArray<string> arguments) => type + "<" + string.Join(',', arguments) + ">";
    public string GetGenericMethodParameter(object? context, int index) => "!!" + index;
    public string GetGenericTypeParameter(object? context, int index) => "!" + index;
    public string GetModifiedType(string modifier, string type, bool required) => modifier + " " + type;
    public string GetPinnedType(string type) => type;
    public string GetPointerType(string type) => type + "*";
    public string GetPrimitiveType(PrimitiveTypeCode code) => code.ToString();
    public string GetSZArrayType(string type) => type + "[]";
}
