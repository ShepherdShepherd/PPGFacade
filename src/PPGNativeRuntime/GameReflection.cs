using System;
using System.Reflection;

namespace PPGNativeRuntime
{
    internal static class GameReflection
    {
        internal static Type FindType(string name, params string[] aliases)
        {
            var game = typeof(CatalogBehaviour).Assembly;
            foreach (var candidate in CandidateNames(name, aliases))
            {
                var type = game.GetType(candidate, false);
                if (type != null) return type;
            }
            return null;
        }

        internal static FieldInfo FindField(Type type, string[] names, Func<FieldInfo, bool> shape = null)
        {
            var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (var current = type; current != null; current = current.BaseType)
            {
                foreach (var name in names)
                {
                    var field = current.GetField(name, flags);
                    if (field != null && (shape == null || shape(field))) return field;
                }
            }
            if (shape == null) return null;
            var matches = new System.Collections.Generic.List<FieldInfo>();
            for (var current = type; current != null; current = current.BaseType)
            {
                foreach (var field in current.GetFields(flags)) if (shape(field)) matches.Add(field);
            }
            return matches.Count == 1 ? matches[0] : null;
        }

        internal static MethodInfo FindMethod(Type type, string[] names, Func<MethodInfo, bool> shape = null)
        {
            var flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            for (var current = type; current != null; current = current.BaseType)
            {
                foreach (var name in names)
                {
                    foreach (var method in current.GetMethods(flags))
                    {
                        if (method.Name == name && !method.ContainsGenericParameters && (shape == null || shape(method))) return method;
                    }
                }
            }
            if (shape == null) return null;
            var matches = new System.Collections.Generic.List<MethodInfo>();
            for (var current = type; current != null; current = current.BaseType)
            {
                foreach (var method in current.GetMethods(flags)) if (!method.ContainsGenericParameters && shape(method)) matches.Add(method);
            }
            return matches.Count == 1 ? matches[0] : null;
        }

        private static string[] CandidateNames(string name, string[] aliases)
        {
            var result = new string[(aliases?.Length ?? 0) + 1];
            result[0] = name;
            if (aliases != null) Array.Copy(aliases, 0, result, 1, aliases.Length);
            return result;
        }
    }
}
