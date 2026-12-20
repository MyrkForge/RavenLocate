using UnityEngine;

namespace ValheimModShared
{
    /// <summary>
    /// Desired state for a managed Minimap pin.
    /// Defaults to Save = false so temporary, queued, and live-moving pins stay
    /// non-persistent and excluded from cartography table sharing.
    /// </summary>
    public sealed class PinSpec
    {
        public Vector3 WorldPos { get; set; }
        public string Name { get; set; } = string.Empty;
        public Minimap.PinType PinType { get; set; } = Minimap.PinType.Icon3;
        public Sprite? Icon { get; set; }
        public Color? Color { get; set; }
        public bool Animate { get; set; }
        public bool IsChecked { get; set; }

        /// <summary>
        /// False for temporary/dynamic/live pins. Cartography table sharing should
        /// only ever apply to true permanent pins when explicitly opted in.
        /// </summary>
        public bool Save { get; set; }
    }
}
