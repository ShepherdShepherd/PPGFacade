using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;

namespace PPGModCompiler.Shared;

public sealed record PeCheckResult(
    bool Ok,
    string? Error,
    List<PolicyFinding> Findings,
    long Size,
    string Sha256,
    string AssemblyName);

/// <summary>
/// Validates a produced assembly using metadata only. This class deliberately never
/// loads the assembly: PEReader/MetadataReader inspect bytes, they do not execute code
/// and they do not call Assembly.Load.
/// </summary>
public static class PeVerifier
{
    public static PeCheckResult Verify(string path, string expectedAssemblyName, long maxBytes, bool enforcePolicy)
    {
        var findings = new List<PolicyFinding>();
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists) return Fail("Output assembly does not exist.");
            if (info.Length < 512) return Fail("Output assembly is too small to be valid .NET.");
            if (info.Length > maxBytes) return Fail($"Output assembly is too large ({info.Length} bytes; limit {maxBytes}).");

            var sha = ComputeSha256(path);

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var pe = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (!pe.HasMetadata) return Fail("Output has no ECMA-335 metadata.");
            if (pe.PEHeaders.CorHeader is null) return Fail("Output is not a managed assembly.");

            var cor = pe.PEHeaders.CorHeader;
            if ((cor.Flags & CorFlags.ILOnly) == 0) return Fail("Assembly contains native code (ILOnly is missing).");
            if ((cor.Flags & CorFlags.NativeEntryPoint) != 0) return Fail("Assembly contains a native entry point.");
            if (cor.EntryPointTokenOrRelativeVirtualAddress != 0) return Fail("Output must be a class library without an entry point.");
            if (pe.PEHeaders.CoffHeader.Machine != Machine.I386)
            {
                return Fail("Output assembly target architecture is not supported.");
            }

            var md = pe.GetMetadataReader();
            if (!md.IsAssembly) return Fail("Output is not an assembly.");

            var asm = md.GetAssemblyDefinition();
            var name = md.GetString(asm.Name);
            if (!string.IsNullOrEmpty(expectedAssemblyName) &&
                !string.Equals(name, expectedAssemblyName, StringComparison.Ordinal))
            {
                return Fail($"Assembly name mismatch (expected {expectedAssemblyName}, actual {name}).");
            }

            if (md.TypeDefinitions.Count > 4096) return Fail("Assembly has an abnormal number of types.");
            if (md.MethodDefinitions.Count > 20000) return Fail("Assembly has an abnormal number of methods.");
            if (cor.ResourcesDirectory.Size > 4 * 1024 * 1024) return Fail("Assembly resources are too large.");

            if (enforcePolicy)
            {
                foreach (var handle in md.TypeReferences)
                {
                    var fullName = GetTypeFullName(md, handle);
                    var hit = Policy.CheckType(fullName, allowSafeReflectionInfrastructure: true);
                    if (hit != null)
                    {
                        Add(findings, hit, fullName);
                    }
                }

                foreach (var handle in md.MemberReferences)
                {
                    var mr = md.GetMemberReference(handle);
                    var parentName = GetParentName(md, mr.Parent);
                    if (parentName is null) continue;
                    var member = md.GetString(mr.Name);
                    var hit = Policy.CheckMember(parentName, member, allowSafeReflectionInfrastructure: true);
                    if (hit != null) Add(findings, hit, parentName + "." + member);
                }

                foreach (var handle in md.MethodDefinitions)
                {
                    var method = md.GetMethodDefinition(handle);
                    if ((method.Attributes & System.Reflection.MethodAttributes.PinvokeImpl) != 0 ||
                        (method.ImplAttributes & System.Reflection.MethodImplAttributes.Unmanaged) != 0)
                    {
                        Add(findings, new PolicyHit("Native code", "P/Invoke", "Assembly contains an unmanaged method."), "P/Invoke");
                    }
                }

                foreach (var handle in md.CustomAttributes)
                {
                    var attr = md.GetCustomAttribute(handle);
                    var typeName = GetAttributeTypeName(md, attr.Constructor);
                    if (typeName is null) continue;
                    var hit = Policy.CheckAttribute(typeName);
                    if (hit != null) Add(findings, hit, typeName);
                }
            }

            if (findings.Count > 0)
            {
                return new PeCheckResult(false, null, findings, info.Length, sha, name);
            }

            return new PeCheckResult(true, null, findings, info.Length, sha, name);
        }
        catch (BadImageFormatException)
        {
            return Fail("Output is not a valid .NET assembly.");
        }
        catch (Exception ex)
        {
            return Fail("Could not verify output assembly: " + ex.Message);
        }

        PeCheckResult Fail(string message) => new(false, message, findings, 0, string.Empty, string.Empty);
    }

    private static void Add(List<PolicyFinding> findings, PolicyHit hit, string symbol)
    {
        if (findings.Count >= 200) return;
        if (findings.Any(f => f.Symbol == symbol && f.Category == hit.Category)) return;
        findings.Add(new PolicyFinding
        {
            File = string.Empty,
            Line = 0,
            Column = 0,
            Symbol = symbol,
            Category = hit.Category,
            Reason = hit.Reason
        });
    }

    private static string? GetAttributeTypeName(MetadataReader md, EntityHandle constructor)
    {
        switch (constructor.Kind)
        {
            case HandleKind.MemberReference:
                var mr = md.GetMemberReference((MemberReferenceHandle)constructor);
                return GetParentName(md, mr.Parent);
            case HandleKind.MethodDefinition:
                var method = md.GetMethodDefinition((MethodDefinitionHandle)constructor);
                return GetTypeDefinitionName(md, method.GetDeclaringType());
            default:
                return null;
        }
    }

    private static string? GetParentName(MetadataReader md, EntityHandle parent)
    {
        return parent.Kind switch
        {
            HandleKind.TypeReference => GetTypeFullName(md, (TypeReferenceHandle)parent),
            HandleKind.TypeDefinition => GetTypeDefinitionName(md, (TypeDefinitionHandle)parent),
            _ => null
        };
    }

    private static string GetTypeDefinitionName(MetadataReader md, TypeDefinitionHandle handle)
    {
        var td = md.GetTypeDefinition(handle);
        var name = md.GetString(td.Name);
        var ns = md.GetString(td.Namespace);
        if (!td.GetDeclaringType().IsNil)
        {
            return GetTypeDefinitionName(md, td.GetDeclaringType()) + "." + name;
        }

        return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    }

    private static string GetTypeFullName(MetadataReader md, TypeReferenceHandle handle)
    {
        var tr = md.GetTypeReference(handle);
        var name = md.GetString(tr.Name);
        var ns = md.GetString(tr.Namespace);
        if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
        {
            return GetTypeFullName(md, (TypeReferenceHandle)tr.ResolutionScope) + "." + name;
        }

        return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    }

    public static string ComputeSha256(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    /// <summary>
    /// Returns every metadata reference that would load another assembly.
    /// Used by --selftest to prove the compiler itself never calls Assembly.Load*.
    /// </summary>
    public static List<string> FindAssemblyLoadReferences(string path)
    {
        var found = new List<string>();
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var pe = new PEReader(stream);
            if (!pe.HasMetadata) return found;
            var md = pe.GetMetadataReader();
            foreach (var handle in md.MemberReferences)
            {
                var mr = md.GetMemberReference(handle);
                var parent = GetParentName(md, mr.Parent);
                if (parent != "System.Reflection.Assembly") continue;
                var name = md.GetString(mr.Name);
                if (name.StartsWith("Load", StringComparison.Ordinal) ||
                    name.Contains("LoadFrom", StringComparison.Ordinal) ||
                    name.Contains("LoadFile", StringComparison.Ordinal) ||
                    name.Contains("ReflectionOnly", StringComparison.Ordinal))
                {
                    found.Add(parent + "." + name);
                }
            }
        }
        catch
        {
        }

        return found;
    }
}

