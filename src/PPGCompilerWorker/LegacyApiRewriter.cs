using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace PPGCompilerWorker;

/// <summary>
/// Rewrites only source locations selected by the compatibility matcher:
/// member bridges replace an unresolved invocation with its declared adapter,
/// while ownership rules redirect existing runtime-owned API calls.
/// </summary>
internal sealed class LegacyApiRewriter : CSharpSyntaxRewriter
{
    internal const string RuleRegisterModification = "intercept.modapi.register-modification";
    internal const string RuleRegisterBackground = "intercept.modapi.register-background";
    internal const string RuleRegisterTool = "intercept.modapi.register-tool";
    internal const string RuleRegisterPower = "intercept.modapi.register-power";
    internal const string RuleRegisterLiquid = "intercept.modapi.register-liquid";
    internal const string RuleEvents = "intercept.modapi.events";

    private readonly HashSet<string> _rules;
    private readonly Dictionary<SyntaxTree, Dictionary<TextSpan, MemberBridgeBinding>> _bridgeSites;

    internal LegacyApiRewriter(HashSet<string> rules, Dictionary<SyntaxTree, Dictionary<TextSpan, MemberBridgeBinding>> bridgeSites = null)
    {
        _rules = rules;
        _bridgeSites = bridgeSites ?? new Dictionary<SyntaxTree, Dictionary<TextSpan, MemberBridgeBinding>>();
    }

    private static readonly ExpressionSyntax RuntimeCompatTarget =
        SyntaxFactory.ParseExpression("global::PPGNativeRuntime.CompatRuntimeApi");

    public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        MemberBridgeBinding bridge = null;
        if (_bridgeSites.TryGetValue(node.SyntaxTree, out var treeSites)) treeSites.TryGetValue(node.Span, out bridge);
        var visited = (InvocationExpressionSyntax?)base.VisitInvocationExpression(node);
        if (visited?.Expression is not MemberAccessExpressionSyntax access) return visited;
        if (bridge != null) return RewriteMatchedBridge(visited, access, bridge);

        var owner = access.Expression.ToString().Replace(" ", string.Empty).TrimStart('@');
        if (owner != "ModAPI" && owner != "global::ModAPI") return visited;
        if (access.Name is IdentifierNameSyntax identifier)
        {
            var simpleReplacement = identifier.Identifier.ValueText switch
            {
                "Register" when _rules.Contains(RuleRegisterModification) && visited.ArgumentList.Arguments.Count == 1 => "RegisterModificationCompat",
                "RegisterLiquid" when _rules.Contains(RuleRegisterLiquid) && visited.ArgumentList.Arguments.Count == 2 => "RegisterLiquidCompat",
                _ => null
            };
            if (simpleReplacement == null) return visited;
            var simpleTarget = SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression, RuntimeCompatTarget, SyntaxFactory.IdentifierName(simpleReplacement));
            return visited.WithExpression(simpleTarget.WithTriviaFrom(access.Expression));
        }
        if (access.Name is not GenericNameSyntax generic) return visited;
        string replacement;
        switch (generic.Identifier.ValueText)
        {
            case "Register" when _rules.Contains(RuleRegisterBackground) && generic.TypeArgumentList.Arguments.Count == 1 && visited.ArgumentList.Arguments.Count == 0:
                replacement = "RegisterBackgroundCompat"; break;
            case "RegisterTool" when _rules.Contains(RuleRegisterTool) && generic.TypeArgumentList.Arguments.Count == 1:
                replacement = "RegisterToolCompat"; break;
            case "RegisterPower" when _rules.Contains(RuleRegisterPower) && generic.TypeArgumentList.Arguments.Count == 1:
                replacement = "RegisterPowerCompat"; break;
            default:
                return visited;
        }
        var target = SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            RuntimeCompatTarget,
            SyntaxFactory.GenericName(replacement).WithTypeArgumentList(generic.TypeArgumentList));
        return visited.WithExpression(target.WithTriviaFrom(access.Expression));
    }

    private static InvocationExpressionSyntax RewriteMatchedBridge(InvocationExpressionSyntax visited, MemberAccessExpressionSyntax access, MemberBridgeBinding binding)
    {
        var adapter = SyntaxFactory.MemberAccessExpression(
            SyntaxKind.SimpleMemberAccessExpression,
            SyntaxFactory.ParseExpression("global::" + binding.AdapterType),
            SyntaxFactory.IdentifierName(binding.AdapterMethod));
        if (binding.Shape != MemberBridgeShape.ExtensionMethod)
            return visited.WithExpression(adapter.WithTriviaFrom(access.Expression));

        // An extension method's receiver is the first argument of the static adapter method.
        var receiver = SyntaxFactory.Argument(access.Expression.WithoutTrivia());
        var arguments = visited.ArgumentList.Arguments.Insert(0, receiver);
        return visited
            .WithExpression(adapter.WithTriviaFrom(access))
            .WithArgumentList(visited.ArgumentList.WithArguments(arguments));
    }

    internal static readonly Dictionary<string, string> LegacyEvents = new Dictionary<string, string>
    {
        ["OnWireCreated"] = "WireBehaviour", ["OnPinCreated"] = "PinBehaviour", ["OnLinkCreated"] = "LinkDeviceBehaviour",
        ["OnWireDestroyed"] = "WireBehaviour", ["OnPinDestroyed"] = "PinBehaviour", ["OnLinkDestroyed"] = "LinkDeviceBehaviour",
        ["OnItemSpawned"] = "UserSpawnEventArgs", ["OnBeforeItemSpawned"] = "UserSpawnEventArgs", ["OnItemRemoved"] = "UserSpawnEventArgs",
        ["OnItemSelected"] = "PhysicalBehaviour", ["OnItemDeselected"] = "PhysicalBehaviour", ["OnItemActivated"] = "PhysicalBehaviour",
        ["OnGunShot"] = "FirearmBehaviour", ["OnDeath"] = "PersonBehaviour"
    };

    public override SyntaxNode? VisitAssignmentExpression(AssignmentExpressionSyntax node)
    {
        var add = node.IsKind(SyntaxKind.AddAssignmentExpression);
        if ((_rules.Contains(RuleEvents)) && (add || node.IsKind(SyntaxKind.SubtractAssignmentExpression)) &&
            node.Left is MemberAccessExpressionSyntax access &&
            LegacyEvents.TryGetValue(access.Name.Identifier.ValueText, out var eventArgument))
        {
            var owner = access.Expression.ToString().Replace(" ", string.Empty).TrimStart('@');
            if (owner == "ModAPI" || owner == "global::ModAPI")
            {
                var visited = (AssignmentExpressionSyntax)base.VisitAssignmentExpression(node)!;
                var method = SyntaxFactory.IdentifierName(add ? "SubscribeEvent" : "UnsubscribeEvent");
                var typedHandler = SyntaxFactory.CastExpression(
                    SyntaxFactory.ParseTypeName("System.EventHandler<" + eventArgument + ">"),
                    SyntaxFactory.ParenthesizedExpression(visited.Right.WithoutTrivia()));
                return SyntaxFactory.InvocationExpression(
                    SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, RuntimeCompatTarget, method),
                    SyntaxFactory.ArgumentList(SyntaxFactory.SeparatedList(new[]
                    {
                        SyntaxFactory.Argument(SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(access.Name.Identifier.ValueText))),
                        SyntaxFactory.Argument(typedHandler)
                    }))).WithTriviaFrom(node);
            }
        }
        return base.VisitAssignmentExpression(node);
    }
}
