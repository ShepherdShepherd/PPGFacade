using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace PPGNativeRuntime
{
    /// <summary>Produces JSON-safe snapshots of arbitrary game values for agents.</summary>
    internal static class ValueDescriber
    {
        public static object Describe(object value) => Describe(value, 0, new HashSet<object>(ReferenceComparer.Instance));

        private static object Describe(object value, int depth, HashSet<object> seen)
        {
            if (value == null) return null;
            if (depth > 8) return "<max-depth>";
            var type = value.GetType();
            if (value is string || value is bool || value is char || value is byte || value is sbyte ||
                value is short || value is ushort || value is int || value is uint || value is long || value is ulong ||
                value is float || value is double || value is decimal)
            {
                if (value is float f && (float.IsNaN(f) || float.IsInfinity(f))) return f.ToString();
                if (value is double d && (double.IsNaN(d) || double.IsInfinity(d))) return d.ToString();
                return value;
            }
            if (type.IsEnum) return value.ToString();
            if (value is Type t) return t.FullName;
            if (value is UnityEngine.Object unity)
            {
                return new JObject
                {
                    ["id"] = unity.GetInstanceID(),
                    ["name"] = unity.name,
                    ["type"] = unity.GetType().FullName
                };
            }
            if (type.IsPrimitive || value is Guid || value is DateTime || value is DateTimeOffset || value is TimeSpan) return value.ToString();

            if (!type.IsValueType && !seen.Add(value)) return "<cycle>";
            try
            {
                if (value is IDictionary dictionary)
                {
                    var items = new JArray();
                    int count = 0;
                    foreach (DictionaryEntry entry in dictionary)
                    {
                        if (count++ >= 100) break;
                        items.Add(new JObject { ["key"] = ToToken(Describe(entry.Key, depth + 1, seen)), ["value"] = ToToken(Describe(entry.Value, depth + 1, seen)) });
                    }
                    return new JObject { ["$type"] = type.FullName, ["$kind"] = "map", ["count"] = dictionary.Count, ["items"] = items };
                }
                if (value is IEnumerable enumerable)
                {
                    var items = new JArray();
                    int count = 0;
                    foreach (var item in enumerable)
                    {
                        if (count++ >= 100) break;
                        items.Add(JToken.FromObject(Describe(item, depth + 1, seen)));
                    }
                    return new JObject { ["$type"] = type.FullName, ["$kind"] = "list", ["items"] = items };
                }

                var result = new JObject { ["$type"] = type.FullName };
                var fields = new List<FieldInfo>();
                for (var current = type; current != null && current != typeof(object) && current != typeof(ValueType); current = current.BaseType)
                {
                    fields.AddRange(current.GetFields(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
                }
                int fieldCount = 0;
                foreach (var field in fields)
                {
                    if (field.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute), false)) continue;
                    if (fieldCount++ >= 64) break;
                    object fieldValue;
                    try { fieldValue = field.GetValue(field.IsStatic ? null : value); }
                    catch (Exception ex) { result[field.Name] = "<error: " + ex.GetType().Name + ">"; continue; }
                    result[field.Name] = Describe(fieldValue, depth + 1, seen) == null ? JValue.CreateNull() : JToken.FromObject(Describe(fieldValue, depth + 1, seen));
                }
                return result;
            }
            finally
            {
                if (!type.IsValueType) seen.Remove(value);
            }
        }

        private sealed class ReferenceComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceComparer Instance = new ReferenceComparer();
            public new bool Equals(object x, object y) => ReferenceEquals(x, y);
            public int GetHashCode(object obj) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(obj);
        }

        internal static JToken ToToken(object value)
        {
            if (value == null) return JValue.CreateNull();
            if (value is JToken token) return token;
            return JToken.FromObject(value);
        }
    }
}

