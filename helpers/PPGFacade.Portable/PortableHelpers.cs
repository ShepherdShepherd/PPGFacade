using System;
using UnityEngine;
#pragma warning disable CS0618 // ModAPI is obsolete in newer builds but remains the common native surface across 1.27 and 1.28.

namespace PPGFacade.Portable
{
    /// <summary>
    /// Small, compiler-neutral wrappers over public APIs present in People Playground
    /// 1.27 and 1.28. Copy these source files into a mod, or reference the compiled
    /// PPGFacade.Portable assembly. No PPGFacade compiler or runtime types are used.
    /// </summary>
    public static class PortableHelpers
    {
        /// <summary>
        /// Adds a category to the active catalog. Returns false when the catalog is not
        /// ready or a category with the same name already exists.
        /// </summary>
        public static bool AddCategory(string name, string description, Sprite icon = null)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A category name is required.", "name");
            CatalogBehaviour catalog = CatalogBehaviour.Main;
            if (catalog == null)
            {
                Debug.LogWarning("[PPGFacade.Portable] Cannot add category '" + name + "' before a map/catalog is loaded.");
                return false;
            }
            if (catalog.ModdedCatalog != null)
            {
                foreach (Category existing in catalog.ModdedCatalog)
                {
                    if (existing != null && string.Equals(existing.name, name, StringComparison.Ordinal))
                    {
                        Debug.LogWarning("[PPGFacade.Portable] Category '" + name + "' already exists.");
                        return false;
                    }
                }
            }
            ModAPI.RegisterCategory(name, description ?? string.Empty, icon);
            return true;
        }

        /// <summary>
        /// Builds a map ScriptableObject with the public fields used by both game
        /// versions. Register it with <see cref="AddMap(Map)"/>.
        /// </summary>
        public static Map CreateMap(string name, string description = "", Sprite thumbnail = null, Sprite preview = null,
            GameObject prefab = null, Action<Transform> instantiateOverride = null, string uniqueIdentity = null)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A map name is required.", "name");
            Map map = ScriptableObject.CreateInstance<Map>();
            map.name = name;
            map.UniqueIdentity = string.IsNullOrWhiteSpace(uniqueIdentity) ? Guid.NewGuid().ToString() : uniqueIdentity;
            map.Description = description ?? string.Empty;
            map.Thumbnail = thumbnail;
            map.Preview = preview;
            map.Prefab = prefab;
            map.InstantiateOverride = instantiateOverride;
            return map;
        }

        /// <summary>
        /// Registers a map with the game's MapRegistry. A generated identity is assigned
        /// when the map has none. Returns false when that identity is already registered.
        /// </summary>
        public static bool AddMap(Map map)
        {
            if (map == null) throw new ArgumentNullException("map");
            if (string.IsNullOrWhiteSpace(map.UniqueIdentity)) map.UniqueIdentity = Guid.NewGuid().ToString();
            if (MapRegistry.HasMap(map.UniqueIdentity))
            {
                Debug.LogWarning("[PPGFacade.Portable] Map identity '" + map.UniqueIdentity + "' is already registered.");
                return false;
            }
            MapRegistry.Register(map);
            return true;
        }

        /// <summary>
        /// Registers a ToolBehaviour subclass as a power through the game's public
        /// ModAPI entry point. Returns false before a map has created ToolLibrary.
        /// </summary>
        public static bool AddPower<T>(string name, string description, Sprite icon, string parent = null)
            where T : ToolBehaviour
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A power name is required.", "name");
            ToolLibrary library = ToolLibrary.Instance;
            if (library == null)
            {
                Debug.LogWarning("[PPGFacade.Portable] Cannot add power '" + name + "' before a map is loaded.");
                return false;
            }
            if (library.Powers != null)
            {
                string typeName = typeof(T).Name;
                foreach (ToolLibrary.Tool existing in library.Powers)
                {
                    if (string.Equals(existing.Type, typeName, StringComparison.Ordinal) &&
                        string.Equals(existing.Name, name, StringComparison.Ordinal))
                    {
                        Debug.LogWarning("[PPGFacade.Portable] Power '" + name + "' (" + typeName + ") already exists.");
                        return false;
                    }
                }
            }
            ModAPI.RegisterPower<T>(name, description ?? string.Empty, icon, parent);
            return true;
        }
    }
}
#pragma warning restore CS0618
