using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using PPGModCompiler.Shared;

namespace PPGCompilerWorker;

/// <summary>
/// Semantic (not textual) analysis of the mod source. Every symbol the compiler
/// resolves is checked against <see cref="Policy"/>, so aliases, using-static,
/// fully qualified names and casts cannot hide a forbidden API.
/// </summary>
internal static class PolicyScanner
{
    private const int MaxFindings = 100;

    public static List<PolicyFinding> Scan(Compilation compilation, string displayRoot, CancellationToken ct,
        ISet<string> auditedPortableFiles = null)
    {
        var findings = new List<PolicyFinding>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var tree in compilation.SyntaxTrees)
        {
            ct.ThrowIfCancellationRequested();
        if (tree.FilePath == SafeApiSource.Marker || tree.FilePath.StartsWith(SafeApiSource.ProviderMarkerPrefix, StringComparison.Ordinal)) continue;
            if (PortableHelperTrust.IsCanonical(tree) ||
                (auditedPortableFiles != null && auditedPortableFiles.Contains(tree.FilePath))) continue;
            var model = compilation.GetSemanticModel(tree, ignoreAccessibility: true);
            var root = tree.GetRoot(ct);

            foreach (var node in root.DescendantNodesAndSelf())
            {
                ct.ThrowIfCancellationRequested();
                if (findings.Count >= MaxFindings) return findings;

                switch (node)
                {
                    case UnsafeStatementSyntax:
                    case PointerTypeSyntax:
                    case FunctionPointerTypeSyntax:
                    case StackAllocArrayCreationExpressionSyntax:
                    case FixedStatementSyntax:
                        Add(node, new PolicyHit("Unsafe code", node.Kind().ToString(), "unsafe, pointers, stackalloc and unmanaged syntax are forbidden"), displayRoot, findings, seen);
                        continue;
                    case ExternAliasDirectiveSyntax:
                        Add(node, new PolicyHit("Extern alias", "extern alias", "extern assembly aliases are forbidden"), displayRoot, findings, seen);
                        continue;
                    case MemberDeclarationSyntax declaration when declaration.Modifiers.Any(SyntaxKind.UnsafeKeyword):
                        Add(declaration, new PolicyHit("Unsafe code", "unsafe", "unsafe members are forbidden"), displayRoot, findings, seen);
                        continue;
                }

                if (IsInsideUsingDirective(node)) continue;

                if (node is AttributeSyntax attribute)
                {
                    CheckSymbol(model.GetSymbolInfo(attribute).Symbol, attribute, model, displayRoot, findings, seen);
                    CheckType(model.GetTypeInfo(attribute).Type, attribute, displayRoot, findings, seen);
                    var raw = attribute.Name.ToString();
                    if (raw is "DllImport" or "DllImportAttribute" or "UnmanagedCallersOnly" or "ModuleInitializer")
                    {
                        Add(attribute, new PolicyHit("Native code / module initialization", raw, "P/Invoke and module initializer attributes are forbidden"), displayRoot, findings, seen);
                    }

                    continue;
                }

                switch (node)
                {
                    case InvocationExpressionSyntax invocation:
                        CheckSymbol(model.GetSymbolInfo(invocation).Symbol, invocation, model, displayRoot, findings, seen);
                        CheckSymbol(model.GetSymbolInfo(invocation.Expression).Symbol, invocation, model, displayRoot, findings, seen);
                        CheckType(model.GetTypeInfo(invocation).Type, invocation, displayRoot, findings, seen);
                        break;
                    case ObjectCreationExpressionSyntax creation:
                        CheckSymbol(model.GetSymbolInfo(creation).Symbol, creation, model, displayRoot, findings, seen);
                        CheckType(model.GetTypeInfo(creation).Type, creation, displayRoot, findings, seen);
                        break;
                    case MemberAccessExpressionSyntax access:
                        CheckSymbol(model.GetSymbolInfo(access).Symbol, access, model, displayRoot, findings, seen);
                        break;
                    case IdentifierNameSyntax identifier:
                        CheckSymbol(model.GetSymbolInfo(identifier).Symbol, identifier, model, displayRoot, findings, seen);
                        break;
                    case TypeSyntax type when node is not PredefinedTypeSyntax:
                        CheckType(model.GetTypeInfo(type).Type, type, displayRoot, findings, seen);
                        break;
                }
            }
        }

        return findings;
    }

    private static bool IsInsideUsingDirective(SyntaxNode node)
    {
        for (var current = node.Parent; current != null; current = current.Parent)
        {
            if (current is UsingDirectiveSyntax) return true;
            if (current is MemberDeclarationSyntax) return false;
        }

        return false;
    }

    private static void CheckSymbol(
        ISymbol? symbol,
        SyntaxNode at,
        SemanticModel model,
        string displayRoot,
        List<PolicyFinding> findings,
        HashSet<string> seen,
        int depth = 0)
    {
        if (symbol == null || depth > 6) return;
        if (IsLegacyFieldReflection(symbol)) return;

        switch (symbol)
        {
            case IAliasSymbol alias:
                CheckSymbol(alias.Target, at, model, displayRoot, findings, seen, depth + 1);
                break;
            case INamespaceSymbol ns:
                if (!ns.IsGlobalNamespace)
                {
                    var hit = Policy.CheckNamespace(ns.ToDisplayString());
                    if (hit != null) Add(at, hit, displayRoot, findings, seen);
                }

                break;
            case INamedTypeSymbol type:
                CheckType(type, at, displayRoot, findings, seen, depth + 1);
                break;
            case IMethodSymbol method:
                CheckType(method.ContainingType, at, displayRoot, findings, seen, depth + 1);
                if (!IsLocalToCompilation(method, model)) CheckMember(method.ContainingType, method.Name, at, displayRoot, findings, seen);
                CheckType(method.ReturnType, at, displayRoot, findings, seen, depth + 1);
                break;
            case IFieldSymbol field:
                CheckType(field.ContainingType, at, displayRoot, findings, seen, depth + 1);
                if (!IsLocalToCompilation(field, model)) CheckMember(field.ContainingType, field.Name, at, displayRoot, findings, seen);
                CheckType(field.Type, at, displayRoot, findings, seen, depth + 1);
                break;
            case IPropertySymbol property:
                CheckType(property.ContainingType, at, displayRoot, findings, seen, depth + 1);
                if (!IsLocalToCompilation(property, model)) CheckMember(property.ContainingType, property.Name, at, displayRoot, findings, seen);
                CheckType(property.Type, at, displayRoot, findings, seen, depth + 1);
                break;
            case IEventSymbol @event:
                CheckType(@event.ContainingType, at, displayRoot, findings, seen, depth + 1);
                break;
            case ILocalSymbol local:
                CheckType(local.Type, at, displayRoot, findings, seen, depth + 1);
                break;
            case IParameterSymbol parameter:
                CheckType(parameter.Type, at, displayRoot, findings, seen, depth + 1);
                break;
        }
    }

    // Legacy mods commonly read and write private fields/properties through
    // FieldInfo and PropertyInfo. Those operations stay supported, while
    // MethodInfo/Invoke, Assembly and every other reflection family remain
    // blocked. New code should prefer NativeAccess.
    private static bool IsLegacyFieldReflection(ISymbol symbol)
    {
        var type = symbol as INamedTypeSymbol ?? symbol.ContainingType;
        if (type == null) return false;
        var name = type.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat).Replace("global::", string.Empty);
        if (name is "System.Reflection.FieldInfo" or "System.Reflection.PropertyInfo" or
            "System.Reflection.BindingFlags" or "System.Reflection.MemberInfo" or
            "System.Reflection.FieldAttributes")
        {
            return true;
        }

        if (name == "System.Type")
        {
            return symbol.Name is "GetField" or "GetFields" or "GetProperty" or "GetProperties" or
                "get_BaseType" or "get_IsValueType" or "IsInstanceOfType";
        }

        return name == "System.Object" && symbol.Name == "GetType";
    }

    // The compiler-owned ModAPI override is defined in the mod compilation. Calls
    // to it (including JSON forwarding methods) are not calls into game metadata;
    // the generated forwarding methods are emitted into the same verified module.
    // User-declared types are harmless here too: they are ordinary mod code whose
    // dangerous dependencies are still checked recursively.
    private static bool IsLocalToCompilation(ISymbol symbol, SemanticModel model)
    {
        return SymbolEqualityComparer.Default.Equals(symbol.ContainingAssembly, model.Compilation.Assembly);
    }

    private static void CheckMember(
        INamedTypeSymbol? containingType,
        string member,
        SyntaxNode at,
        string displayRoot,
        List<PolicyFinding> findings,
        HashSet<string> seen)
    {
        if (containingType == null) return;
        var hit = Policy.CheckMember(GetFullName(containingType), member);
        if (hit != null) Add(at, hit, displayRoot, findings, seen);
    }

    private static void CheckType(
        ITypeSymbol? type,
        SyntaxNode at,
        string displayRoot,
        List<PolicyFinding> findings,
        HashSet<string> seen,
        int depth = 0)
    {
        if (type == null || depth > 8) return;
        if (type is INamedTypeSymbol namedReflection && IsLegacyFieldReflection(namedReflection)) return;

        if (type.TypeKind == TypeKind.Dynamic)
        {
            Add(at, new PolicyHit("dynamic", "dynamic", "dynamic dispatch is forbidden"), displayRoot, findings, seen);
            return;
        }

        switch (type)
        {
            case IPointerTypeSymbol:
                Add(at, new PolicyHit("Unsafe code", "pointer", "pointer types are forbidden"), displayRoot, findings, seen);
                return;
            case IArrayTypeSymbol array:
                CheckType(array.ElementType, at, displayRoot, findings, seen, depth + 1);
                return;
            case ITypeParameterSymbol:
                return;
            case INamedTypeSymbol named:
                var fullName = GetFullName(named);
                var hit = Policy.CheckType(fullName);
                if (hit != null) Add(at, hit, displayRoot, findings, seen);

                if (named.ContainingType != null)
                {
                    CheckType(named.ContainingType, at, displayRoot, findings, seen, depth + 1);
                }

                if (named.IsGenericType)
                {
                    foreach (var argument in named.TypeArguments)
                    {
                        CheckType(argument, at, displayRoot, findings, seen, depth + 1);
                    }
                }

                break;
        }
    }

    private static string GetFullName(INamedTypeSymbol type)
    {
        return type.OriginalDefinition.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)
            .Replace("global::", string.Empty)
            .Replace('+', '.');
    }

    private static void Add(
        SyntaxNode node,
        PolicyHit hit,
        string displayRoot,
        List<PolicyFinding> findings,
        HashSet<string> seen)
    {
        var span = node.GetLocation().GetLineSpan();
        var file = span.Path ?? string.Empty;
        if (!string.IsNullOrEmpty(displayRoot) && file.StartsWith(displayRoot, StringComparison.OrdinalIgnoreCase))
        {
            file = file.Substring(displayRoot.Length).TrimStart('\\', '/');
        }

        if (string.IsNullOrEmpty(file)) file = "source";

        var line = span.StartLinePosition.Line + 1;
        var column = span.StartLinePosition.Character + 1;
        var key = $"{file}|{line}|{column}|{hit.Category}|{hit.Symbol}";
        if (!seen.Add(key)) return;

        findings.Add(new PolicyFinding
        {
            File = file,
            Line = line,
            Column = column,
            Symbol = hit.Symbol,
            Category = hit.Category,
            Reason = hit.Reason
        });
    }
}
