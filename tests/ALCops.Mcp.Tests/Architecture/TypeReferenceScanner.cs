using System.Collections.Immutable;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace ALCops.Mcp.Tests.Architecture;

/// <summary>
/// Lists the types from other assemblies that each type of a compiled assembly references: in its base type,
/// interfaces, constraints, attributes, member signatures and method bodies. It reads the metadata of the file,
/// because reflection does not show what a method body uses.
/// </summary>
/// <remarks>
/// Not seen, because the compiler leaves no type reference behind: a <c>nameof</c>, an inlined constant or enum
/// value, and a <c>typeof</c> in an attribute argument (stored as text). Use of a type through another type of the
/// same assembly is reported on that other type.
/// </remarks>
internal static class TypeReferenceScanner
{
    /// <summary>
    /// Returns the matching references per type, for the types that have any. A nested type (a compiler-generated lambda or
    /// async class included) counts as part of its outermost type.
    /// </summary>
    public static SortedDictionary<string, SortedSet<string>> Scan(
        string assemblyPath, Func<string, bool> isScannedNamespace, Func<string, bool> isReportedAssembly)
    {
        using var peReader = new PEReader(File.OpenRead(assemblyPath));
        var reader = peReader.GetMetadataReader();
        var result = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);

        foreach (var handle in reader.TypeDefinitions)
        {
            var type = reader.GetTypeDefinition(handle);
            var typeNamespace = reader.GetString(type.Namespace);
            if (!type.GetDeclaringType().IsNil || !isScannedNamespace(typeNamespace))
                continue;

            var collector = new Collector(peReader, reader, isReportedAssembly);
            collector.VisitType(type);
            if (collector.Found.Count > 0)
                result.Add($"{typeNamespace}.{reader.GetString(type.Name)}", collector.Found);
        }

        return result;
    }

    /// <summary>
    /// Walks one type. It is also the signature decoder's callback: the decoder hands every type in a signature,
    /// generic arguments and array elements included, to <see cref="GetTypeFromReference"/>, which records it. The
    /// decoded shape itself is of no interest, so every other callback returns nothing.
    /// </summary>
    private sealed class Collector(PEReader peReader, MetadataReader reader, Func<string, bool> isReportedAssembly)
        : ISignatureTypeProvider<object?, object?>
    {
        private static readonly Dictionary<ushort, OperandType> OperandTypes = typeof(OpCodes).GetFields()
            .Select(field => (OpCode)field.GetValue(null)!)
            .ToDictionary(opCode => unchecked((ushort)opCode.Value), opCode => opCode.OperandType);

        public SortedSet<string> Found { get; } = new(StringComparer.Ordinal);

        public void VisitType(TypeDefinition type)
        {
            Visit(type.BaseType);
            VisitAttributes(type.GetCustomAttributes());
            VisitGenericParameters(type.GetGenericParameters());

            foreach (var handle in type.GetInterfaceImplementations())
                Visit(reader.GetInterfaceImplementation(handle).Interface);

            foreach (var handle in type.GetFields())
            {
                var field = reader.GetFieldDefinition(handle);
                field.DecodeSignature(this, null);
                VisitAttributes(field.GetCustomAttributes());
            }

            foreach (var handle in type.GetProperties())
            {
                var property = reader.GetPropertyDefinition(handle);
                property.DecodeSignature(this, null);
                VisitAttributes(property.GetCustomAttributes());
            }

            foreach (var handle in type.GetEvents())
            {
                var @event = reader.GetEventDefinition(handle);
                Visit(@event.Type);
                VisitAttributes(@event.GetCustomAttributes());
            }

            foreach (var handle in type.GetMethods())
                VisitMethod(reader.GetMethodDefinition(handle));

            foreach (var handle in type.GetNestedTypes())
                VisitType(reader.GetTypeDefinition(handle));
        }

        private void VisitMethod(MethodDefinition method)
        {
            method.DecodeSignature(this, null);
            VisitAttributes(method.GetCustomAttributes());
            VisitGenericParameters(method.GetGenericParameters());
            foreach (var handle in method.GetParameters())
                VisitAttributes(reader.GetParameter(handle).GetCustomAttributes());

            // An abstract method has no body.
            if (method.RelativeVirtualAddress == 0)
                return;

            var body = peReader.GetMethodBody(method.RelativeVirtualAddress);
            Visit(body.LocalSignature);
            foreach (var region in body.ExceptionRegions)
                Visit(region.CatchType);
            VisitInstructions(body.GetILReader());
        }

        /// <summary>Steps over the instructions; the ones whose operand is a metadata token name a type or a member.</summary>
        private void VisitInstructions(BlobReader il)
        {
            while (il.RemainingBytes > 0)
            {
                // 0xFE is the first byte of every two-byte opcode.
                ushort opCode = il.ReadByte();
                if (opCode == 0xFE)
                    opCode = (ushort)(0xFE00 | il.ReadByte());

                switch (OperandTypes[opCode])
                {
                    case OperandType.InlineField:
                    case OperandType.InlineMethod:
                    case OperandType.InlineSig:
                    case OperandType.InlineTok:
                    case OperandType.InlineType:
                        Visit(MetadataTokens.EntityHandle(il.ReadInt32()));
                        break;
                    case OperandType.InlineNone:
                        break;
                    case OperandType.ShortInlineBrTarget:
                    case OperandType.ShortInlineI:
                    case OperandType.ShortInlineVar:
                        il.Offset += 1;
                        break;
                    case OperandType.InlineVar:
                        il.Offset += 2;
                        break;
                    case OperandType.InlineBrTarget:
                    case OperandType.InlineI:
                    case OperandType.InlineString:
                    case OperandType.ShortInlineR:
                        il.Offset += 4;
                        break;
                    case OperandType.InlineI8:
                    case OperandType.InlineR:
                        il.Offset += 8;
                        break;
                    case OperandType.InlineSwitch:
                        var targets = il.ReadInt32();
                        il.Offset += targets * 4;
                        break;
                    default:
                        throw new NotSupportedException($"Unknown operand type of opcode 0x{opCode:X}.");
                }
            }
        }

        private void VisitAttributes(CustomAttributeHandleCollection handles)
        {
            foreach (var handle in handles)
                Visit(reader.GetCustomAttribute(handle).Constructor);
        }

        private void VisitGenericParameters(GenericParameterHandleCollection handles)
        {
            foreach (var handle in handles)
            {
                var parameter = reader.GetGenericParameter(handle);
                VisitAttributes(parameter.GetCustomAttributes());
                foreach (var constraint in parameter.GetConstraints())
                    Visit(reader.GetGenericParameterConstraint(constraint).Type);
            }
        }

        /// <summary>Records what a token refers to. A definition in the scanned assembly itself needs no case.</summary>
        private void Visit(EntityHandle handle)
        {
            if (handle.IsNil)
                return;

            switch (handle.Kind)
            {
                case HandleKind.TypeReference:
                    Record((TypeReferenceHandle)handle);
                    break;
                case HandleKind.TypeSpecification:
                    reader.GetTypeSpecification((TypeSpecificationHandle)handle).DecodeSignature(this, null);
                    break;
                case HandleKind.MemberReference:
                    var member = reader.GetMemberReference((MemberReferenceHandle)handle);
                    Visit(member.Parent);
                    if (member.GetKind() == MemberReferenceKind.Field)
                        member.DecodeFieldSignature(this, null);
                    else
                        member.DecodeMethodSignature(this, null);
                    break;
                case HandleKind.MethodSpecification:
                    var method = reader.GetMethodSpecification((MethodSpecificationHandle)handle);
                    Visit(method.Method);
                    method.DecodeSignature(this, null);
                    break;
                case HandleKind.StandaloneSignature:
                    var signature = reader.GetStandaloneSignature((StandaloneSignatureHandle)handle);
                    if (signature.GetKind() == StandaloneSignatureKind.LocalVariables)
                        signature.DecodeLocalSignature(this, null);
                    else
                        signature.DecodeMethodSignature(this, null);
                    break;
            }
        }

        /// <summary>
        /// Decides by assembly, not by namespace: the MCP SDK puts its registration extensions in
        /// <c>Microsoft.Extensions.DependencyInjection</c>.
        /// </summary>
        private void Record(TypeReferenceHandle handle)
        {
            var type = reader.GetTypeReference(handle);
            var name = reader.GetString(type.Name);
            while (type.ResolutionScope.Kind == HandleKind.TypeReference)
            {
                type = reader.GetTypeReference((TypeReferenceHandle)type.ResolutionScope);
                name = $"{reader.GetString(type.Name)}+{name}";
            }

            if (type.ResolutionScope.Kind != HandleKind.AssemblyReference)
                return;

            var assembly = reader.GetAssemblyReference((AssemblyReferenceHandle)type.ResolutionScope);
            if (isReportedAssembly(reader.GetString(assembly.Name)))
                Found.Add($"{reader.GetString(type.Namespace)}.{name}");
        }

        public object? GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            Record(handle);
            return null;
        }

        public object? GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind)
        {
            Visit(handle);
            return null;
        }

        public object? GetArrayType(object? elementType, ArrayShape shape) => null;
        public object? GetByReferenceType(object? elementType) => null;
        public object? GetFunctionPointerType(MethodSignature<object?> signature) => null;
        public object? GetGenericInstantiation(object? genericType, ImmutableArray<object?> typeArguments) => null;
        public object? GetGenericMethodParameter(object? genericContext, int index) => null;
        public object? GetGenericTypeParameter(object? genericContext, int index) => null;
        public object? GetModifiedType(object? modifier, object? unmodifiedType, bool isRequired) => null;
        public object? GetPinnedType(object? elementType) => null;
        public object? GetPointerType(object? elementType) => null;
        public object? GetPrimitiveType(PrimitiveTypeCode typeCode) => null;
        public object? GetSZArrayType(object? elementType) => null;
        public object? GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => null;
    }
}
