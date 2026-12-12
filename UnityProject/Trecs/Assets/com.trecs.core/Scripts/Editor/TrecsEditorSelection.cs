using System;
using Unity.Scripting.LifecycleManagement;

namespace Trecs
{
    /// <summary>
    /// Editor-side shared state for "which World is the user currently
    /// debugging?". The Trecs editor windows (Time Travel, Systems, Entities)
    /// all read and write this so selecting a world in one window switches
    /// the others to match. Mirrors the role <c>UnityEditor.Selection</c>
    /// plays for GameObjects.
    /// </summary>
    public static partial class TrecsEditorSelection
    {
        // Cleared when its world is disposed.
        [NoAutoStaticsCleanup]
        static World _activeWorld;

        static TrecsEditorSelection()
        {
            WorldRegistry.WorldUnregistered += world =>
            {
                if (world == _activeWorld)
                {
                    ActiveWorld = null;
                }
            };
        }

        public static World ActiveWorld
        {
            get => _activeWorld;
            set
            {
                if (_activeWorld == value)
                {
                    return;
                }
                _activeWorld = value;
                ActiveWorldChanged?.Invoke(value);
            }
        }

        // Subscribers are windows, which stay open across Play mode.
        [NoAutoStaticsCleanup]
        public static event Action<World> ActiveWorldChanged;
    }
}
