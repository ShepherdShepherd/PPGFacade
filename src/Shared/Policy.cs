using System;
using System.Collections.Generic;

namespace PPGModCompiler.Shared;

public sealed record PolicyHit(string Category, string Symbol, string Reason);

/// <summary>
/// Central deny policy. It is used twice:
///  1. during Roslyn semantic analysis of the mod source, and
///  2. against the metadata of the emitted assembly (so compiler-generated or
///     obfuscated references cannot slip through).
/// The policy is deliberately deny-by-default for everything that can leave the
/// game process: file system, process creation, registry, reflection, P/Invoke,
/// networking, deserialization and dynamic invocation.
/// </summary>
public static class Policy
{
    private sealed record NamespaceRule(string Prefix, string Category, string Reason, string[]? AllowedTypes = null);

    /// <summary>
    /// Name fragments that identify mod-loader functionality. Shared with the
    /// injected runtime guard so compile-time and runtime rules cannot drift apart.
    /// </summary>
    public static readonly string[] ModLoaderNameFragments =
    {
        "ModLoader", "IModLoader", "EmptyModLoader", "ModLoaderRegistry", "ModdingApi",
        "LuaMod", "ModSteamSource", "ModFolderSource", "ModificationManager",
        "ModExtraMetadataLoader", "ModWorkshop"
    };

    public static readonly string[] ModLoaderNamespacePrefixes = { "Modding.", "LegacyMods." };

    public const string SteamTypePrefix = "Steam";
    public const string SteamEngineTypePrefix = "SteamEngine";
    public const string SteamLowerPrefix = "steam";
    public const string SteamEngineLowerPrefix = "steamengine";

    private static readonly HashSet<string> SafeReflectionIlTypes = new(StringComparer.Ordinal)
    {
        "System.Reflection.FieldInfo",
        "System.Reflection.MethodInfo",
        "System.Reflection.MethodBase",
        "System.Reflection.ParameterInfo",
        "System.Reflection.PropertyInfo",
        "System.Reflection.MemberInfo",
        "System.Reflection.BindingFlags",
        "System.Reflection.FieldAttributes",
        "System.Reflection.Assembly",
        "System.Runtime.CompilerServices.RuntimeHelpers",
        "System.IO.File"
    };

    private static readonly HashSet<string> SafeReflectionIlMembers = new(StringComparer.Ordinal)
    {
        "System.Type.GetField",
        "System.Type.GetFields",
        "System.Type.GetMethods",
        "System.Type.GetProperty",
        "System.Type.GetProperties",
        "System.Type.get_BaseType",
        "System.Type.get_FullName",
        "System.Type.get_AssemblyQualifiedName",
        "System.Type.get_Assembly",
        "System.Type.GetType",
        "System.Type.get_IsValueType",
        "System.Type.IsInstanceOfType",
        "System.Reflection.FieldInfo.GetValue",
        "System.Reflection.FieldInfo.SetValue",
        "System.Reflection.FieldInfo.get_FieldType",
        "System.Reflection.FieldInfo.get_IsPrivate",
        "System.Reflection.FieldInfo.get_DeclaringType",
        "System.Reflection.FieldInfo.get_Name",
        "System.Reflection.MemberInfo.get_Name",
        "System.Reflection.MemberInfo.get_DeclaringType",
        "System.Reflection.MethodBase.get_Name",
        "System.Reflection.MethodBase.get_IsPrivate",
        "System.Reflection.MethodBase.get_ContainsGenericParameters",
        "System.Reflection.MethodBase.GetParameters",
        "System.Reflection.MethodBase.Invoke",
        "System.Reflection.MethodInfo.get_ReturnType",
        "System.Reflection.ParameterInfo.get_ParameterType",
        "System.Reflection.PropertyInfo.GetValue",
        "System.Reflection.PropertyInfo.SetValue",
        "System.Reflection.PropertyInfo.get_PropertyType",
        "System.Reflection.PropertyInfo.get_GetMethod",
        "System.Reflection.PropertyInfo.get_SetMethod",
        "System.Reflection.PropertyInfo.get_Name",
        "System.Reflection.PropertyInfo.get_DeclaringType",
        "System.Object.GetType",
        "System.Runtime.CompilerServices.RuntimeHelpers.InitializeArray",
        "ModAPI.SerialiseJSON",
        "ModAPI.DeleteJSON",
        "System.IO.File.ReadAllBytes",
        "System.IO.File.ReadAllText",
        "System.IO.File.Exists",
        "System.IO.Path.GetFullPath",
        "System.IO.Path.IsPathRooted",
        "System.IO.Path.Combine"
    };


    private static readonly NamespaceRule[] NamespaceRules =
    {
        new("System.IO", "文件系统", "禁止直接访问文件系统（防窃取、勒索、持久化）", new[] { "System.IO.Path", "System.IO.MemoryStream" }),
        new("System.IO.Compression", "压缩", "禁止压缩/解压（防压缩炸弹与载荷落地）"),
        new("System.Reflection", "反射/动态加载", "禁止反射与动态加载程序集（防绕过安全检查）", new[] { "System.Reflection.DefaultMemberAttribute" }),
        new("System.Runtime.Loader", "程序集加载", "禁止加载程序集"),
        new("System.Runtime.InteropServices", "本机代码", "禁止 P/Invoke 或非托管代码（防执行任意机器码）"),
        new("System.Runtime.Remoting", "远程调用", "禁止远程调用"),
        new("System.Diagnostics", "进程/诊断", "禁止启动进程、读写其他进程（防病毒与提权）", new[]
        {
            "System.Diagnostics.DebuggableAttribute",
            "System.Diagnostics.DebuggerStepThroughAttribute",
            "System.Diagnostics.DebuggerHiddenAttribute",
            "System.Diagnostics.DebuggerBrowsableAttribute",
            "System.Diagnostics.DebuggerBrowsableState",
            "System.Diagnostics.DebuggerDisplayAttribute"
        }),
        new("System.Net", "网络", "禁止联网（防下载载荷、回传数据）"),
        new("System.Security", "安全/加密", "禁止访问安全与加密 API"),
        new("System.Web", "Web", "禁止 Web API"),
        new("System.Management", "WMI", "禁止使用 WMI"),
        new("System.DirectoryServices", "目录服务", "禁止使用目录服务"),
        new("System.ServiceProcess", "系统服务", "禁止操作 Windows 服务"),
        new("System.Configuration", "配置", "禁止读取应用配置"),
        new("System.Resources", "资源程序集", "禁止加载资源程序集"),
        new("System.CodeDom", "代码生成", "禁止运行时编译代码"),
        new("System.Runtime.Serialization", "序列化", "禁止反序列化（防反序列化漏洞）"),
        new("System.Xml", "XML", "禁止 XML 解析（防 XXE/实体炸弹）"),
        new("System.Dynamic", "dynamic", "禁止 dynamic 动态调用"),
        new("Microsoft.CSharp", "dynamic", "禁止 dynamic 动态调用"),
        new("Newtonsoft.Json", "序列化", "禁止使用 Json.NET（其类型解析可绕过静态检查）"),
        new("Microsoft.Win32", "注册表", "禁止读写注册表（防持久化与提权）"),
        new("System.EnterpriseServices", "COM+", "禁止 COM+ 调用"),
        new("System.Messaging", "消息队列", "禁止消息队列"),
        new("UnityEngine.Networking", "网络", "禁止网络访问"),
        new("Modding", "模组加载器", "禁止访问模组加载器命名空间"),
        new("LegacyMods", "模组加载器", "禁止访问旧版模组加载器命名空间"),
        new("Steamworks", "Steam API", "禁止直接调用 Steam API"),
        new("Facepunch", "Steam API", "禁止直接调用 Steam API")
    };

    private static readonly Dictionary<string, PolicyHit> DeniedTypes = new(StringComparer.Ordinal)
    {
        ["System.AppDomain"] = new("沙箱逃逸", "System.AppDomain", "禁止访问 AppDomain（防加载程序集/逃逸）"),
        ["System.Activator"] = new("反射构造", "System.Activator", "禁止反射创建对象"),
        ["System.Reflection.Assembly"] = new("程序集加载", "Assembly", "禁止加载程序集"),
        ["ModLoader"] = new("加载器", "ModLoader", "禁止调用游戏模组加载器"),
        ["Modding.ModLoaderRegistry"] = new("加载器", "ModLoaderRegistry", "禁止调用游戏模组加载器"),
        ["System.Runtime.CompilerServices.Unsafe"] = new("非托管内存", "Unsafe", "禁止 Unsafe 非托管内存操作"),
        ["System.Runtime.CompilerServices.RuntimeHelpers"] = new("运行时", "RuntimeHelpers", "禁止 RuntimeHelpers 运行时操作"),
        ["System.Runtime.CompilerServices.ModuleInitializerAttribute"] = new("加载时执行", "ModuleInitializer", "禁止模块初始化器（在程序集加载时执行代码）"),
        ["System.Runtime.CompilerServices.UnmanagedCallersOnlyAttribute"] = new("本机代码", "UnmanagedCallersOnly", "禁止非托管导出")
    };

    private static readonly Dictionary<string, string> DeniedTypeMembers = new(StringComparer.Ordinal)
    {
        ["System.Type.GetType"] = "禁止按名称解析类型（反射调用）",
        ["System.Type.Assembly"] = "禁止从 Type 取得程序集",
        ["System.Type.Module"] = "禁止从 Type 取得模块",
        ["System.Type.GetMethod"] = "禁止按名称查找方法（反射调用）",
        ["System.Type.GetMethods"] = "禁止按名称查找方法（反射调用）",
        ["System.Type.GetField"] = "禁止按名称查找字段（反射调用）",
        ["System.Type.GetFields"] = "禁止按名称查找字段（反射调用）",
        ["System.Type.GetProperty"] = "禁止按名称查找属性（反射调用）",
        ["System.Type.GetProperties"] = "禁止按名称查找属性（反射调用）",
        ["System.Type.GetMember"] = "禁止按名称查找成员（反射调用）",
        ["System.Type.GetMembers"] = "禁止按名称查找成员（反射调用）",
        ["System.Type.GetConstructor"] = "禁止查找构造函数（反射调用）",
        ["System.Type.GetConstructors"] = "禁止查找构造函数（反射调用）",
        ["System.Type.GetEvent"] = "禁止查找事件（反射调用）",
        ["System.Type.GetEvents"] = "禁止查找事件（反射调用）",
        ["System.Type.InvokeMember"] = "禁止反射调用成员",
        ["System.Type.GetInterfaceMap"] = "禁止反射接口映射",
        ["System.Type.GetTypeFromProgID"] = "禁止按 ProgID 创建 COM 对象",
        ["System.Type.GetTypeFromCLSID"] = "禁止按 CLSID 创建 COM 对象",
        ["System.Delegate.CreateDelegate"] = "禁止从方法句柄创建委托（反射调用）",
        ["System.Delegate.DynamicInvoke"] = "禁止动态调用委托",
        ["System.Environment.Exit"] = "禁止退出游戏进程",
        ["System.Environment.FailFast"] = "禁止强制终止进程",
        ["System.Environment.CommandLine"] = "禁止读取命令行",
        ["System.Environment.GetCommandLineArgs"] = "禁止读取命令行",
        ["System.Environment.GetEnvironmentVariable"] = "禁止读取环境变量",
        ["System.Environment.GetEnvironmentVariables"] = "禁止读取环境变量",
        ["System.Environment.SetEnvironmentVariable"] = "禁止修改环境变量",
        ["System.Environment.ExpandEnvironmentVariables"] = "禁止展开环境变量",
        ["System.Environment.GetFolderPath"] = "禁止探测系统目录",
        ["System.Environment.CurrentDirectory"] = "禁止访问/切换工作目录",
        ["System.Environment.SystemDirectory"] = "禁止探测系统目录",
        ["System.Environment.MachineName"] = "禁止读取机器名",
        ["System.Environment.UserName"] = "禁止读取用户名",
        ["System.Environment.UserDomainName"] = "禁止读取域名",
        ["System.Environment.GetLogicalDrives"] = "禁止枚举磁盘",
        ["ModAPI.SerialiseJSON"] = "禁止通过游戏 API 写文件（可能越权修改其他模组）",
        ["ModAPI.DeleteJSON"] = "禁止通过游戏 API 删除文件（可能越权删除其他模组）",
        ["Utils.HttpDownload"] = "禁止下载网络内容",
        ["Utils.HttpGet"] = "禁止发起网络请求",
        ["Utils.HttpPost"] = "禁止发起网络请求",
        ["Utils.OpenURL"] = "禁止打开外部链接",
        ["Utils.FileToAudioClip"] = "禁止读取任意文件",
        ["Utils.GetMD5ForFile"] = "禁止读取任意文件",
        ["Utils.LoadSprite"] = "禁止按路径读取任意文件",
        ["Utils.LoadTexture"] = "禁止按路径读取任意文件",
        ["Utils.AssertValidThumbnail"] = "禁止读取任意文件",
        ["Utils.IsFamilyShared"] = "禁止访问 Steam 家庭共享状态",
        ["UnityEngine.Application.OpenURL"] = "禁止打开外部链接",
        ["UnityEngine.Application.Quit"] = "禁止退出游戏进程",
        ["UnityEngine.ScreenCapture.CaptureScreenshot"] = "禁止写入截图文件"
    };

    public static PolicyHit? CheckType(string? fullTypeName, bool allowSafeReflectionInfrastructure = false)
    {
        if (string.IsNullOrWhiteSpace(fullTypeName)) return null;

        var name = Normalize(fullTypeName);

        var nameHit = CheckForbiddenName(name);
        if (nameHit != null) return nameHit;

        if (allowSafeReflectionInfrastructure && SafeReflectionIlTypes.Contains(name))
        {
            return null;
        }

        if (DeniedTypes.TryGetValue(name, out var direct))
        {
            return direct;
        }

        foreach (var rule in NamespaceRules)
        {
            if (!IsNamespaceMatch(name, rule.Prefix)) continue;
            if (rule.AllowedTypes != null)
            {
                foreach (var allowed in rule.AllowedTypes)
                {
                    if (name.Equals(allowed, StringComparison.Ordinal) ||
                        name.StartsWith(allowed + ".", StringComparison.Ordinal))
                    {
                        return null;
                    }
                }
            }

            return new PolicyHit(rule.Category, name, rule.Reason);
        }

        return null;
    }

    public static PolicyHit? CheckNamespace(string? namespaceName)
    {
        if (string.IsNullOrWhiteSpace(namespaceName)) return null;
        var name = Normalize(namespaceName);
        foreach (var rule in NamespaceRules)
        {
            if (name.Equals(rule.Prefix, StringComparison.Ordinal) || IsNamespaceMatch(name, rule.Prefix))
            {
                return new PolicyHit(rule.Category, name, rule.Reason);
            }
        }

        return null;
    }

    public static PolicyHit? CheckMember(string? containingType, string? memberName, bool allowSafeReflectionInfrastructure = false)
    {
        if (string.IsNullOrWhiteSpace(containingType) || string.IsNullOrWhiteSpace(memberName)) return null;
        var type = Normalize(containingType);
        var key = type + "." + memberName;

        var nameHit = CheckForbiddenName(type);
        if (nameHit != null) return nameHit;

        if (allowSafeReflectionInfrastructure && SafeReflectionIlMembers.Contains(key))
        {
            return null;
        }

        if (DeniedTypeMembers.TryGetValue(key, out var reason))
        {
            return new PolicyHit("反射/动态调用", key, reason);
        }

        return null;
    }

    public static PolicyHit? CheckAttribute(string? attributeTypeName)
    {
        if (string.IsNullOrWhiteSpace(attributeTypeName)) return null;
        var full = Normalize(attributeTypeName);

        var typeHit = CheckType(full);
        if (typeHit != null) return typeHit;

        var name = full.EndsWith("Attribute", StringComparison.Ordinal)
            ? full.Substring(0, full.Length - "Attribute".Length)
            : full;

        return name switch
        {
            "System.Runtime.InteropServices.DllImport" => new PolicyHit("本机代码", "DllImport", "禁止 P/Invoke 导入本机 DLL"),
            "System.Runtime.InteropServices.UnmanagedCallersOnly" => new PolicyHit("本机代码", "UnmanagedCallersOnly", "禁止导出非托管函数"),
            "System.Runtime.CompilerServices.ModuleInitializer" => new PolicyHit("加载时执行", "ModuleInitializer", "禁止模块初始化器"),
            "System.Security.SuppressUnmanagedCodeSecurity" => new PolicyHit("本机代码", "SuppressUnmanagedCodeSecurity", "禁止关闭非托管代码安全检查"),
            "System.Runtime.CompilerServices.NativeCallable" => new PolicyHit("本机代码", "NativeCallable", "禁止本机回调导出"),
            _ => null
        };
    }

    /// <summary>
    /// Rules that are easier to express on the type name than on a namespace:
    /// anything Steam-related, and anything that loads or manages mods.
    /// </summary>
    private static PolicyHit? CheckForbiddenName(string name)
    {
        var shortName = ShortName(name);
        if (shortName.StartsWith(SteamTypePrefix, StringComparison.Ordinal) &&
            !shortName.StartsWith(SteamEngineTypePrefix, StringComparison.Ordinal))
        {
            return new PolicyHit("Steam", name, "禁止访问 Steam 相关功能");
        }

        foreach (var fragment in ModLoaderNameFragments)
        {
            if (name.IndexOf(fragment, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return new PolicyHit("模组加载器", name, "禁止访问模组加载器功能");
            }
        }

        foreach (var prefix in ModLoaderNamespacePrefixes)
        {
            if (name.StartsWith(prefix, StringComparison.Ordinal))
            {
                return new PolicyHit("模组加载器", name, "禁止访问模组加载器功能");
            }
        }

        return null;
    }

    private static string ShortName(string name)
    {
        var dot = name.LastIndexOf('.');
        var plus = name.LastIndexOf('+');
        var index = Math.Max(dot, plus);
        return index >= 0 ? name.Substring(index + 1) : name;
    }

    private static string Normalize(string name)
    {
        return name.Replace('+', '.').Trim();
    }

    private static bool IsNamespaceMatch(string typeOrNamespace, string prefix)
    {
        return typeOrNamespace.Equals(prefix, StringComparison.Ordinal) ||
               typeOrNamespace.StartsWith(prefix + ".", StringComparison.Ordinal);
    }
}
