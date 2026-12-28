using System;
using System.Collections.Generic;
using Indey.UIPrefabBuilder.Logging;
using UnityEditor;

namespace Indey.UIPrefabBuilder.Config
{
    /// <summary>
    /// Optional host-project extension point for syncing project-specific typography assets
    /// (e.g. ScriptableObject tables or style sheets) into <see cref="TypographyConfig"/>.
    /// Projects without an implementation incur zero runtime or UI overhead.
    /// </summary>
    public interface ITextStyleSyncProvider
    {
        string DisplayName { get; }
        bool TrySync(TypographyConfig target, out string summary);
    }

    public static class TextStyleSyncRegistry
    {
        private static List<ITextStyleSyncProvider> _cached;

        public static bool HasProviders => GetProviders().Count > 0;

        public static IReadOnlyList<ITextStyleSyncProvider> GetProviders()
        {
            if (_cached != null) return _cached;

            _cached = new List<ITextStyleSyncProvider>();
            var types = TypeCache.GetTypesDerivedFrom<ITextStyleSyncProvider>();
            foreach (var type in types)
            {
                if (type == null || type.IsAbstract || type.IsInterface) continue;
                if (type.GetConstructor(Type.EmptyTypes) == null) continue;
                try
                {
                    if (Activator.CreateInstance(type) is ITextStyleSyncProvider instance)
                        _cached.Add(instance);
                }
                catch (Exception e)
                {
                    ConsoleLogger.Warning($"[TextStyleSyncRegistry] Failed to instantiate {type.FullName}: {e.Message}");
                }
            }
            return _cached;
        }
    }
}
