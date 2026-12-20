using System;
using System.Reflection;

namespace PPGFacade.Portable
{
    /// <summary>
    /// Safe reflection over private fields and non-virtual methods declared by the
    /// running game's Assembly-CSharp. It has no dependency on a mod compiler.
    /// </summary>
    public static class NativeAccess
    {
        private static readonly Assembly GameAssembly = typeof(CatalogBehaviour).Assembly;
        private static readonly string[] ForbiddenTypePrefixes = new string[]
        {
            "System.IO", "System.Reflection", "System.Runtime.InteropServices", "System.Net",
            "System.Diagnostics", "System.Security", "System.Runtime.Serialization", "System.Xml",
            "Microsoft.Win32", "Steamworks", "Facepunch"
        };
        private static readonly string[] ForbiddenNames = new string[]
        {
            "ModLoader", "IModLoader", "EmptyModLoader", "ModLoaderRegistry", "ModdingApi", "LuaMod",
            "ModSteamSource", "ModFolderSource", "ModificationManager", "ModExtraMetadataLoader", "ModWorkshop"
        };

        public static object GetField(object instance, string fieldName)
        {
            if (instance == null) throw new ArgumentNullException("instance");
            return FindInstanceField(instance.GetType(), fieldName).GetValue(instance);
        }

        public static T GetField<T>(object instance, string fieldName)
        {
            object value = GetField(instance, fieldName);
            return value == null ? default(T) : (T)value;
        }

        public static void SetField(object instance, string fieldName, object value)
        {
            if (instance == null) throw new ArgumentNullException("instance");
            if (instance.GetType().IsValueType) throw new InvalidOperationException("SetField cannot mutate a boxed value type.");
            FieldInfo field = FindInstanceField(instance.GetType(), fieldName);
            ValidateValue(field, value);
            field.SetValue(instance, value);
        }

        public static void SetField<T>(object instance, string fieldName, T value)
        {
            SetField(instance, fieldName, (object)value);
        }

        public static object GetStaticField(Type gameType, string fieldName)
        {
            return FindStaticField(gameType, fieldName).GetValue(null);
        }

        public static T GetStaticField<T>(Type gameType, string fieldName)
        {
            object value = GetStaticField(gameType, fieldName);
            return value == null ? default(T) : (T)value;
        }

        public static void SetStaticField(Type gameType, string fieldName, object value)
        {
            FieldInfo field = FindStaticField(gameType, fieldName);
            ValidateValue(field, value);
            field.SetValue(null, value);
        }

        public static void SetStaticField<T>(Type gameType, string fieldName, T value)
        {
            SetStaticField(gameType, fieldName, (object)value);
        }

        public static void Call(object instance, string methodName, params object[] arguments)
        {
            InvokeMethod(FindInstanceMethod(instance, methodName, arguments), instance, arguments);
        }

        public static T Call<T>(object instance, string methodName, params object[] arguments)
        {
            object value = InvokeMethod(FindInstanceMethod(instance, methodName, arguments), instance, arguments);
            return value == null ? default(T) : (T)value;
        }

        public static void CallStatic(Type gameType, string methodName, params object[] arguments)
        {
            InvokeMethod(FindStaticMethod(gameType, methodName, arguments), null, arguments);
        }

        public static T CallStatic<T>(Type gameType, string methodName, params object[] arguments)
        {
            object value = InvokeMethod(FindStaticMethod(gameType, methodName, arguments), null, arguments);
            return value == null ? default(T) : (T)value;
        }

        private static FieldInfo FindInstanceField(Type type, string fieldName)
        {
            return FindField(type, fieldName, BindingFlags.Instance | BindingFlags.NonPublic);
        }

        private static FieldInfo FindStaticField(Type type, string fieldName)
        {
            return FindField(type, fieldName, BindingFlags.Static | BindingFlags.NonPublic);
        }

        private static FieldInfo FindField(Type type, string fieldName, BindingFlags scope)
        {
            EnsureGameType(type);
            ValidateMemberName(fieldName);
            Type current = type;
            while (current != null && current != typeof(object))
            {
                EnsureGameType(current);
                FieldInfo field = current.GetField(fieldName, scope | BindingFlags.DeclaredOnly);
                if (field != null)
                {
                    if (!field.IsPrivate) throw new InvalidOperationException("NativeAccess only exposes private fields: " + field.DeclaringType.FullName + "." + field.Name);
                    ValidateMemberName(field.Name);
                    ValidateMemberType(field.FieldType);
                    return field;
                }
                current = current.BaseType;
            }
            throw new MissingFieldException(type.FullName, fieldName);
        }

        private static void ValidateValue(FieldInfo field, object value)
        {
            if (value == null)
            {
                if (field.FieldType.IsValueType) throw new ArgumentException("A null value cannot be assigned to a value-type field.", "value");
                return;
            }
            if (!field.FieldType.IsInstanceOfType(value)) throw new ArgumentException("The value is not assignable to " + field.FieldType.FullName + ".", "value");
        }

        private static MethodInfo FindInstanceMethod(object instance, string methodName, object[] arguments)
        {
            if (instance == null) throw new ArgumentNullException("instance");
            return LocateMethod(instance.GetType(), methodName, arguments, BindingFlags.Instance);
        }

        private static MethodInfo FindStaticMethod(Type gameType, string methodName, object[] arguments)
        {
            return LocateMethod(gameType, methodName, arguments, BindingFlags.Static);
        }

        private static MethodInfo LocateMethod(Type type, string methodName, object[] arguments, BindingFlags scope)
        {
            EnsureGameType(type);
            ValidateMemberName(methodName);
            object[] actual = arguments ?? new object[0];
            Type current = type;
            while (current != null && current != typeof(object))
            {
                EnsureGameType(current);
                foreach (MethodInfo method in current.GetMethods(scope | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (method.Name != methodName || !method.IsPrivate || method.ContainsGenericParameters) continue;
                    ParameterInfo[] parameters = method.GetParameters();
                    if (parameters.Length != actual.Length) continue;
                    bool match = true;
                    for (int i = 0; i < parameters.Length; i++)
                    {
                        object value = actual[i];
                        if (value == null) { if (parameters[i].ParameterType.IsValueType) { match = false; break; } }
                        else if (!parameters[i].ParameterType.IsInstanceOfType(value)) { match = false; break; }
                    }
                    if (!match) continue;
                    if (!method.IsPrivate) throw new InvalidOperationException("NativeAccess only exposes private methods: " + method.DeclaringType.FullName + "." + method.Name);
                    ValidateMemberName(method.Name);
                    ValidateMemberType(method.ReturnType);
                    foreach (ParameterInfo parameter in method.GetParameters()) ValidateMemberType(parameter.ParameterType);
                    return method;
                }
                current = current.BaseType;
            }
            throw new MissingMethodException(type.FullName, methodName);
        }

        private static object InvokeMethod(MethodInfo method, object instance, object[] arguments)
        {
            return method.Invoke(instance, arguments ?? new object[0]);
        }

        private static void ValidateMemberType(Type type)
        {
            if (type == null) throw new InvalidOperationException("Unsupported member type.");
            if (type.IsByRef) type = type.GetElementType();
            string fullName = type.FullName;
            if (fullName == null) throw new InvalidOperationException("Unsupported open generic member type.");
            if (IsForbiddenName(fullName)) throw new InvalidOperationException("Access to this member type is forbidden: " + fullName);
            for (int i = 0; i < ForbiddenTypePrefixes.Length; i++)
            {
                string prefix = ForbiddenTypePrefixes[i];
                if (fullName.Equals(prefix, StringComparison.Ordinal) || fullName.StartsWith(prefix + ".", StringComparison.Ordinal))
                    throw new InvalidOperationException("Access to this member type is forbidden: " + fullName);
            }
            if (type.IsArray) ValidateMemberType(type.GetElementType());
        }

        private static void EnsureGameType(Type type)
        {
            if (type == null) throw new ArgumentNullException("type");
            if (type.FullName == null || IsForbiddenName(type.FullName) || type.Assembly != GameAssembly)
                throw new InvalidOperationException("NativeAccess only accepts game classes from Assembly-CSharp (Steam and loader types are forbidden): " + (type.FullName ?? "<unknown>"));
        }

        private static bool IsForbiddenName(string name)
        {
            if (string.IsNullOrEmpty(name)) return true;
            string shortName = name.Substring(name.LastIndexOfAny(new char[] { '.', '+' }) + 1);
            if (shortName.StartsWith("Steam", StringComparison.Ordinal) && !shortName.StartsWith("SteamEngine", StringComparison.Ordinal)) return true;
            for (int i = 0; i < ForbiddenNames.Length; i++) if (name.IndexOf(ForbiddenNames[i], StringComparison.OrdinalIgnoreCase) >= 0) return true;
            if (name.IndexOf("steam", StringComparison.OrdinalIgnoreCase) >= 0 && name.IndexOf("steamengine", StringComparison.OrdinalIgnoreCase) < 0) return true;
            return name.StartsWith("Modding.", StringComparison.Ordinal) || name.StartsWith("LegacyMods.", StringComparison.Ordinal);
        }

        private static void ValidateMemberName(string name)
        {
            if (string.IsNullOrEmpty(name) || name.Length > 128) throw new ArgumentException("Invalid member name.", "name");
        }
    }
}
