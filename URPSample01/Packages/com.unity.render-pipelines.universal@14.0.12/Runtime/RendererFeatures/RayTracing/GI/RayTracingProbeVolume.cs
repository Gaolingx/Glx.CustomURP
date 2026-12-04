using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// Authored bounds of the GI probe volume. The probe grid spans the BoxCollider exactly: the
    /// component owns the probe counts, the box size and orientation own the spacing and rotation.
    /// The centre offset only nudges the grid; it never changes the derived spacing or counts.
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent, RequireComponent(typeof(BoxCollider))]
    [AddComponentMenu("Rendering/Ray Tracing Probe Volume")]
    public sealed class RayTracingProbeVolume : MonoBehaviour
    {
        [SerializeField, Range(2, RayTracingProbeUpdate.MaxProbesPerAxis)]
        [Tooltip("Probes along the box's local X axis. The spacing follows from the box size.")]
        int m_CountX = 8;

        [SerializeField, Range(2, RayTracingProbeUpdate.MaxProbesPerAxis)]
        [Tooltip("Probes along the box's local Y axis. The spacing follows from the box size.")]
        int m_CountY = 4;

        [SerializeField, Range(2, RayTracingProbeUpdate.MaxProbesPerAxis)]
        [Tooltip("Probes along the box's local Z axis. The spacing follows from the box size.")]
        int m_CountZ = 8;

        [SerializeField]
        [Tooltip("Moves the grid centre in the transform's local space, to correct a box that cannot be moved itself. " +
                 "Spacing and probe counts still follow from the box size.")]
        Vector3 m_GridCenterOffset;

        static readonly List<RayTracingProbeVolume> s_Active = new List<RayTracingProbeVolume>();
        static bool s_ReportedMultiple;
        BoxCollider m_Collider;

        /// <summary>Grid centre shift in the transform's local space. The box size keeps owning the spacing.</summary>
        public Vector3 gridCenterOffset
        {
            get => m_GridCenterOffset;
            set => m_GridCenterOffset = value;
        }

        /// <summary>Probes per local axis. Two is the minimum: a single-probe axis has no extent to span.</summary>
        public Vector3Int probeCounts
        {
            get => new Vector3Int(m_CountX, m_CountY, m_CountZ);
            set
            {
                m_CountX = Mathf.Clamp(value.x, 2, RayTracingProbeUpdate.MaxProbesPerAxis);
                m_CountY = Mathf.Clamp(value.y, 2, RayTracingProbeUpdate.MaxProbesPerAxis);
                m_CountZ = Mathf.Clamp(value.z, 2, RayTracingProbeUpdate.MaxProbesPerAxis);
            }
        }

        void OnEnable()
        {
            m_Collider = GetComponent<BoxCollider>();
            if (!s_Active.Contains(this)) s_Active.Add(this);
        }

        void OnDisable() => s_Active.Remove(this);

        // The probe producer serves one volume per scene. A second volume is reported once and ignored
        // so the active grid stays unambiguous.
        internal static bool TryGetLayout(Scene scene, out Vector3 origin, out Vector3 spacing,
            out Quaternion rotation, out Vector3Int counts)
        {
            origin = Vector3.zero;
            spacing = Vector3.one;
            rotation = Quaternion.identity;
            counts = new Vector3Int(2, 2, 2);
            RayTracingProbeVolume found = null;
            foreach (var volume in s_Active)
            {
                if (!volume || !volume.isActiveAndEnabled || volume.gameObject.scene != scene) continue;
                if (found != null)
                {
                    if (!s_ReportedMultiple)
                    {
                        s_ReportedMultiple = true;
                        Debug.LogWarning("More than one Ray Tracing Probe Volume in the scene; only the first one drives the probe grid.", volume);
                    }
                    continue;
                }
                found = volume;
            }
            return found != null && found.TryGetLayout(out origin, out spacing, out rotation, out counts);
        }

        // origin is the unrotated corner of probe (0,0,0): the producer adds the rotated offset from
        // the volume centre, so the corner only has to reconstruct that centre.
        bool TryGetLayout(out Vector3 origin, out Vector3 spacing, out Quaternion rotation, out Vector3Int counts)
        {
            origin = Vector3.zero;
            spacing = Vector3.one;
            rotation = Quaternion.identity;
            counts = new Vector3Int(2, 2, 2);
            if (m_Collider == null) m_Collider = GetComponent<BoxCollider>();
            if (m_Collider == null) return false;

            var t = transform;
            var size = Vector3.Scale(m_Collider.size, t.lossyScale);
            counts = new Vector3Int(
                Mathf.Clamp(m_CountX, 2, RayTracingProbeUpdate.MaxProbesPerAxis),
                Mathf.Clamp(m_CountY, 2, RayTracingProbeUpdate.MaxProbesPerAxis),
                Mathf.Clamp(m_CountZ, 2, RayTracingProbeUpdate.MaxProbesPerAxis));
            spacing = new Vector3(size.x / (counts.x - 1), size.y / (counts.y - 1), size.z / (counts.z - 1));
            if (spacing.x <= 0f || spacing.y <= 0f || spacing.z <= 0f) return false;

            rotation = t.rotation;
            origin = t.TransformPoint(m_Collider.center + m_GridCenterOffset) - size * 0.5f;
            return true;
        }
    }
}
