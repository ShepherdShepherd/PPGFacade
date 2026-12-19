using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;

namespace PPGNativeRuntime
{
    internal static class CompatEventRegistry
    {
        private static readonly HashSet<string> Allowed = new HashSet<string>(StringComparer.Ordinal)
        {
            "OnWireCreated", "OnPinCreated", "OnLinkCreated", "OnWireDestroyed", "OnPinDestroyed", "OnLinkDestroyed",
            "OnItemSpawned", "OnBeforeItemSpawned", "OnItemRemoved", "OnItemSelected", "OnItemDeselected",
            "OnItemActivated", "OnGunShot", "OnDeath"
        };
        private static readonly Dictionary<string, Slot> Slots = new Dictionary<string, Slot>(StringComparer.Ordinal);
        private static readonly Type ModApiType = GameReflection.FindType("ModAPI");

        private sealed class Entry { internal ManagedMod Owner; internal Delegate Handler; }
        private sealed class Slot
        {
            internal string Name;
            internal FieldInfo Field;
            internal Delegate Forwarder;
            internal readonly List<Entry> Entries = new List<Entry>();
        }
        private sealed class Forwarder<T>
        {
            private readonly Slot _slot;
            internal Forwarder(Slot slot) { _slot = slot; }
            public void Invoke(object sender, T args)
            {
                Entry[] copy;
                lock (_slot.Entries) copy = _slot.Entries.ToArray();
                foreach (var entry in copy)
                {
                    try { ((EventHandler<T>)entry.Handler)(sender, args); }
                    catch (Exception ex) { RuntimeLog.Write("event " + _slot.Name + " handler failed: " + Unwrap(ex)); }
                }
            }
        }

        internal static void Subscribe(string name, Delegate handler)
        {
            if (handler == null) return;
            var slot = Resolve(name);
            lock (slot.Entries) slot.Entries.Add(new Entry { Owner = LegacyActivationContext.Current, Handler = handler });
            EnsureAttached(slot);
            RuntimeLog.Write("subscribed event " + name + " for " + (LegacyActivationContext.Current?.Manifest.Name ?? "<unowned>"));
        }

        internal static void Unsubscribe(string name, Delegate handler)
        {
            if (handler == null || !Slots.TryGetValue(name, out var slot)) return;
            lock (slot.Entries)
            {
                for (var i = slot.Entries.Count - 1; i >= 0; i--)
                {
                    if (Delegate.Equals(slot.Entries[i].Handler, handler))
                    {
                        slot.Entries.RemoveAt(i);
                        break;
                    }
                }
            }
            if (slot.Entries.Count == 0) Detach(slot);
        }

        internal static void ReleaseOwner(ManagedMod owner)
        {
            foreach (var slot in Slots.Values)
            {
                int removed = 0;
                lock (slot.Entries) removed = slot.Entries.RemoveAll(e => ReferenceEquals(e.Owner, owner));
                if (removed > 0) RuntimeLog.Write("released " + removed + " event subscription(s) for " + owner.Manifest.Name + ": " + slot.Name);
                if (slot.Entries.Count == 0) Detach(slot);
            }
        }

        internal static void EnsureAttachedAll()
        {
            foreach (var slot in Slots.Values) if (slot.Entries.Count > 0) EnsureAttached(slot);
        }

        private static Slot Resolve(string name)
        {
            if (!Allowed.Contains(name)) throw new ArgumentException("Unknown legacy event contract: " + name, nameof(name));
            if (Slots.TryGetValue(name, out var known)) return known;
            if ((object)ModApiType == null) throw new InvalidOperationException("The game ModAPI type is unavailable.");
            var field = GameReflection.FindField(ModApiType, new[] { name });
            if (field == null || !typeof(Delegate).IsAssignableFrom(field.FieldType) || field.FieldType.GetGenericArguments().Length != 1)
                throw new InvalidOperationException("The game event surface is unavailable: " + name);
            var slot = new Slot { Name = name, Field = field };
            var t = field.FieldType.GetGenericArguments()[0];
            var forwarderType = typeof(Forwarder<>).MakeGenericType(t);
            var constructor = forwarderType.GetConstructor(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(Slot) }, null);
            var forwarder = constructor.Invoke(new object[] { slot });
            slot.Forwarder = Delegate.CreateDelegate(field.FieldType, forwarder, forwarderType.GetMethod("Invoke"));
            Slots[name] = slot;
            return slot;
        }

        private static void EnsureAttached(Slot slot)
        {
            if (slot == null || slot.Forwarder == null) return;
            lock (slot.Entries)
            {
                var current = slot.Field.GetValue(null) as Delegate;
                if (current != null)
                {
                    foreach (var item in current.GetInvocationList()) if (item == slot.Forwarder) return;
                }
                slot.Field.SetValue(null, Delegate.Combine(current, slot.Forwarder));
            }
        }

        private static void Detach(Slot slot)
        {
            lock (slot.Entries)
            {
                var current = slot.Field.GetValue(null) as Delegate;
                if (current != null) slot.Field.SetValue(null, Delegate.Remove(current, slot.Forwarder));
            }
        }

        private static Exception Unwrap(Exception ex) => ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
    }
}
