using System;
using System.Collections.Generic;
using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    internal struct RayTracingProbeConfig
    {
        // Unrotated corner of probe (0,0,0). The grid rotates about its own centre.
        internal Vector3 origin;
        internal Vector3 spacing;
        internal Quaternion rotation;
        internal int countX, countY, countZ;
        internal int budget;
        internal int raysPerProbe;
        internal bool feedback, relocation, classification, freezeDirections;
        // minFrontDistance is a world-space clearance. The producer keeps it at least as large as
        // probeViewBias so the biased lookup cannot cross a surface relocation avoids. momentCap is
        // a multiple of |spacing|, matching RTXGI's length(probeSpacing) * 1.5.
        internal float previousWeight, relocationLimit, minFrontDistance, insideBackfaceFraction, momentCap;
        internal float feedbackAlbedoCap;
        internal float tMin, tMax;

        internal int count => countX * countY * countZ;

        // The producer captures the config at construction, so a settings change has to replace it.
        internal bool Matches(in RayTracingProbeConfig other)
        {
            return origin == other.origin && MatchesScrollable(other);
        }

        internal bool MatchesScrollable(in RayTracingProbeConfig other)
        {
            return spacing == other.spacing && rotation == other.rotation &&
                countX == other.countX && countY == other.countY && countZ == other.countZ &&
                budget == other.budget && raysPerProbe == other.raysPerProbe &&
                feedback == other.feedback && relocation == other.relocation &&
                classification == other.classification && freezeDirections == other.freezeDirections &&
                previousWeight == other.previousWeight && relocationLimit == other.relocationLimit &&
                minFrontDistance == other.minFrontDistance &&
                insideBackfaceFraction == other.insideBackfaceFraction && momentCap == other.momentCap &&
                feedbackAlbedoCap == other.feedbackAlbedoCap && tMin == other.tMin && tMax == other.tMax;
        }

        internal static RayTracingProbeConfig Default => new RayTracingProbeConfig
        {
            origin = new Vector3(-3.5f, 0.5f, -3.5f), spacing = Vector3.one, rotation = Quaternion.identity,
            countX = 8, countY = 4, countZ = 8,
            budget = 16, raysPerProbe = 256,
            feedback = false, relocation = true, classification = true, freezeDirections = false,
            previousWeight = 0.97f, relocationLimit = 0.45f, minFrontDistance = 1f,
            insideBackfaceFraction = 0.25f, momentCap = 1.5f, feedbackAlbedoCap = 0.9f,
            tMin = 0.002f, tMax = 30f
        };
    }

    internal static class RayTracingProbeScrollMath
    {
        internal static int PositiveMod(int value, int count)
        {
            int result = value % count;
            return result < 0 ? result + count : result;
        }

        internal static Vector3Int CellDelta(Vector3 localDelta, Vector3 spacing)
        {
            return new Vector3Int(
                Mathf.RoundToInt(localDelta.x / spacing.x),
                Mathf.RoundToInt(localDelta.y / spacing.y),
                Mathf.RoundToInt(localDelta.z / spacing.z));
        }

        internal static Vector3Int PhysicalToLogical(Vector3Int physical, Vector3Int counts, Vector3Int scroll)
        {
            return new Vector3Int(
                PositiveMod(physical.x - scroll.x, counts.x),
                PositiveMod(physical.y - scroll.y, counts.y),
                PositiveMod(physical.z - scroll.z, counts.z));
        }

        internal static bool IsNewSlot(Vector3Int logical, Vector3Int counts, Vector3Int delta)
        {
            return delta.x > 0 && logical.x >= counts.x - delta.x ||
                   delta.x < 0 && logical.x < -delta.x ||
                   delta.y > 0 && logical.y >= counts.y - delta.y ||
                   delta.y < 0 && logical.y < -delta.y ||
                   delta.z > 0 && logical.z >= counts.z - delta.z ||
                   delta.z < 0 && logical.z < -delta.z;
        }

        internal static void CollectExposedSlots(Vector3Int counts, Vector3Int scroll, Vector3Int delta, List<uint> destination)
        {
            int count = counts.x * counts.y * counts.z;
            for (int probe = 0; probe < count; ++probe)
            {
                var physical = new Vector3Int(probe % counts.x, probe / (counts.x * counts.z), (probe / counts.x) % counts.z);
                if (IsNewSlot(PhysicalToLogical(physical, counts, scroll), counts, delta))
                    destination.Add((uint)probe);
            }
        }
    }

    // Scene-owned probe producer for the GI probe cache. One batch (B probes x R rays) per
    // scene frame. Relocation/classification reserve a fixed 32-ray maintenance prefix, and that
    // prefix alone never enters the irradiance/distance convolution. Publication is double
    // buffered: the batch reads the previously published generation and the swap happens only
    // after every dispatch of the batch, so a consumer never sees a half-updated atlas.
    internal sealed class RayTracingProbeUpdate : IDisposable
    {
        // Per-axis probe limit. The atlases are Texture2DArrays, so the limit is the slice count and
        // the per-slice size, not a 2D atlas dimension.
        internal const int MaxProbesPerAxis = 25;
        const int IrrInterior = 6, IrrTile = 8;
        const int DistInterior = 14, DistTile = 16;
        const int FixedRays = 32;
        const int CounterCount = 8;
        const int MaxDispatchGroups = 65535;
        static readonly ProfilingSampler s_BatchSampler = new ProfilingSampler("G2 Probe Batch");

        static readonly int s_Rays = Shader.PropertyToID("_GlxProbeRays");
        static readonly int s_Results = Shader.PropertyToID("_GlxProbeResults");
        static readonly int s_Counters = Shader.PropertyToID("_GlxProbeCounters");
        static readonly int s_Data = Shader.PropertyToID("_GlxProbeData");
        static readonly int s_DataNext = Shader.PropertyToID("_GlxProbeDataNext");
        static readonly int s_Published = Shader.PropertyToID("_GlxProbePublished");
        static readonly int s_PublishedNext = Shader.PropertyToID("_GlxProbePublishedNext");
        static readonly int s_Updated = Shader.PropertyToID("_GlxProbeUpdated");
        static readonly int s_Batch = Shader.PropertyToID("_GlxProbeBatch");
        static readonly int s_IrrWrite = Shader.PropertyToID("_GlxProbeIrrWrite");
        static readonly int s_IrrPrev = Shader.PropertyToID("_GlxProbeIrrPrev");
        static readonly int s_DistWrite = Shader.PropertyToID("_GlxProbeDistWrite");
        static readonly int s_DistPrev = Shader.PropertyToID("_GlxProbeDistPrev");
        static readonly int s_Scene = Shader.PropertyToID("_GlxScene");
        static readonly int s_SkyCube = Shader.PropertyToID("_GlxProbeSkyCube");
        static readonly int s_SkyCubeHDR = Shader.PropertyToID("_GlxProbeSkyCubeHDR");
        static readonly int s_SkyScale = Shader.PropertyToID("_GlxProbeSkyScale");
        static readonly int s_SkyMode = Shader.PropertyToID("_GlxProbeSkyMode");
        static readonly int s_SkySH = Shader.PropertyToID("_GlxProbeSkySH");
        // Published generation, read by the probe closest hit for the 1-hop feedback term and by
        // the material-side consumer. Kept as globals so one binding serves ray tracing and draws.
        // Internal so the fallback can publish an invalid snapshot when nothing is ready.
        internal static readonly int s_IrrSnapshot = Shader.PropertyToID("_GlxProbeIrrSnapshot");
        internal static readonly int s_DistSnapshot = Shader.PropertyToID("_GlxProbeDistSnapshot");
        internal static readonly int s_StateSnapshot = Shader.PropertyToID("_GlxProbeStateSnapshot");
        internal static readonly int s_PublishedSnapshot = Shader.PropertyToID("_GlxProbePublishedSnapshot");
        static readonly int s_IrrSize = Shader.PropertyToID("_GlxProbeIrrSize");
        static readonly int s_DistSize = Shader.PropertyToID("_GlxProbeDistSize");
        static readonly int s_CountX = Shader.PropertyToID("_GlxProbeCountX");
        static readonly int s_CountY = Shader.PropertyToID("_GlxProbeCountY");
        static readonly int s_CountZ = Shader.PropertyToID("_GlxProbeCountZ");
        static readonly int s_Origin = Shader.PropertyToID("_GlxProbeOrigin");
        static readonly int s_Spacing = Shader.PropertyToID("_GlxProbeSpacing");
        static readonly int s_Rotation = Shader.PropertyToID("_GlxProbeRotation");
        internal static readonly int s_SnapshotValid = Shader.PropertyToID("_GlxProbeSnapshotValid");
        // Query biases, bound as globals so changing them never rebuilds the atlas.
        static readonly int s_ScrollX = Shader.PropertyToID("_GlxProbeScrollX");
        static readonly int s_ScrollY = Shader.PropertyToID("_GlxProbeScrollY");
        static readonly int s_ScrollZ = Shader.PropertyToID("_GlxProbeScrollZ");
        internal static readonly int s_NormalBias = Shader.PropertyToID("_GlxProbeNormalBias");
        internal static readonly int s_ViewBias = Shader.PropertyToID("_GlxProbeViewBias");
        static readonly int s_FeedbackEnabled = Shader.PropertyToID("_GlxProbeFeedbackEnabled");
        static readonly int s_FeedbackCap = Shader.PropertyToID("_GlxProbeFeedbackAlbedoCap");

        readonly RayTracingProbeConfig m_Config;
        readonly RayTracingShader m_Trace;
        readonly ComputeShader m_Update;
        readonly uint[] m_ZeroCounters = new uint[CounterCount];
        readonly uint[] m_ZeroProbes;
        readonly Vector4[] m_InitialData;
        readonly uint[] m_BatchIndices;

        RenderTexture[] m_Irr, m_Dist;
        ComputeBuffer[] m_Data, m_Published;
        ComputeBuffer m_Updated, m_Batch, m_Rays, m_Results, m_Counters;
        RayTracingSceneResources m_Scene;
        RayTracingAccelerationStructure m_Snapshot;
        int m_Publish, m_Rotation, m_BatchVersion, m_UpdateCount, m_LastFrame = int.MinValue;
        Vector3 m_AnchorOrigin;
        Vector3Int m_Scroll, m_ScrollDelta;
        readonly Queue<uint> m_PriorityQueue = new Queue<uint>();
        readonly HashSet<uint> m_PrioritySet = new HashSet<uint>();
        float m_NormalBias, m_ViewBias;
        bool m_Allocated, m_Disposed;

        internal RayTracingProbeUpdate(in RayTracingProbeConfig config, RayTracingShader trace, ComputeShader update)
        {
            if (trace == null || update == null) throw new ArgumentNullException(trace == null ? nameof(trace) : nameof(update));
            m_Config = config;
            m_Config.countX = Mathf.Clamp(m_Config.countX, 2, MaxProbesPerAxis);
            m_Config.countY = Mathf.Clamp(m_Config.countY, 2, MaxProbesPerAxis);
            m_Config.countZ = Mathf.Clamp(m_Config.countZ, 2, MaxProbesPerAxis);
            m_Config.budget = Mathf.Clamp(m_Config.budget, 1, m_Config.count);
            int reservedRays = m_Config.relocation || m_Config.classification ? FixedRays + 1 : 0;
            m_Config.raysPerProbe = Mathf.Max(m_Config.raysPerProbe, reservedRays);
            m_Trace = trace;
            m_Update = update;
            m_ZeroProbes = new uint[m_Config.count];
            m_InitialData = new Vector4[m_Config.count];
            for (int i = 0; i < m_InitialData.Length; ++i) m_InitialData[i] = new Vector4(0, 0, 0, 1);
            m_BatchIndices = new uint[m_Config.budget];
            m_AnchorOrigin = m_Config.origin;
        }

        // Pure translation of an unchanged volume moves the grid in whole cells. Overlapping
        // probes stay in their physical slots; scrolling wraps the logical-to-physical mapping.
        internal void SyncOrigin(Vector3 requestedOrigin)
        {
            Vector3 local = Quaternion.Inverse(m_Config.rotation) * (requestedOrigin - m_AnchorOrigin);
            var cells = RayTracingProbeScrollMath.CellDelta(local, m_Config.spacing);
            if (cells.x == 0 && cells.y == 0 && cells.z == 0) return;
            m_AnchorOrigin += m_Config.rotation * Vector3.Scale((Vector3)cells, m_Config.spacing);
            var counts = new Vector3Int(m_Config.countX, m_Config.countY, m_Config.countZ);
            m_Scroll = new Vector3Int(
                RayTracingProbeScrollMath.PositiveMod(m_Scroll.x + cells.x, counts.x),
                RayTracingProbeScrollMath.PositiveMod(m_Scroll.y + cells.y, counts.y),
                RayTracingProbeScrollMath.PositiveMod(m_Scroll.z + cells.z, counts.z));
            m_ScrollDelta += cells;
            var exposed = new List<uint>();
            RayTracingProbeScrollMath.CollectExposedSlots(counts, m_Scroll, cells, exposed);
            foreach (uint probe in exposed)
                if (m_PrioritySet.Add(probe)) m_PriorityQueue.Enqueue(probe);
        }

        // The batch split into trace/resolve and the relocation/classification maintenance pair,
        // each recorded only when the sampler is enabled.
        static readonly ProfilingSampler s_TraceUpdateSampler = new ProfilingSampler("G2 Probe Trace And Update");
        static readonly ProfilingSampler s_MaintainSampler = new ProfilingSampler("G2 Relocate Classify");
        static readonly ProfilingSampler s_CopyStateSampler = new ProfilingSampler("G2 Probe Copy State");
        static readonly ProfilingSampler s_PrepareSampler = new ProfilingSampler("G2 Probe Prepare");
        static readonly ProfilingSampler s_MaintainProbeSampler = new ProfilingSampler("G2 Probe Maintain");
        static readonly ProfilingSampler s_PublishMaskSampler = new ProfilingSampler("G2 Probe Publish Mask");
        static readonly ProfilingSampler s_TraceSampler = new ProfilingSampler("G2 Probe Trace");
        static readonly ProfilingSampler s_IrradianceSampler = new ProfilingSampler("G2 Probe Irradiance");
        static readonly ProfilingSampler s_DistanceSampler = new ProfilingSampler("G2 Probe Distance");
        // The maintenance prefix only exists for the passes that consume it. Without relocation
        // and classification every traced ray contributes to the irradiance/distance convolution.
        int fixedRays => m_Config.relocation || m_Config.classification ? FixedRays : 0;
        internal int sliceCount => m_Config.countY;
        internal bool ready => m_Allocated && m_BatchVersion > 0;

        // Debug views read the published generation, never the batch write target.
        internal RenderTexture publishedIrradiance => m_Allocated ? m_Irr[m_Publish] : null;
        internal RenderTexture publishedDistance => m_Allocated ? m_Dist[m_Publish] : null;

        // Query-side biases are settings, not producer config: they move the lookup point and must
        // not trigger a cold restart of the atlas.
        internal void SetQueryBias(float normalBias, float viewBias)
        {
            m_NormalBias = normalBias;
            m_ViewBias = viewBias;
        }

        // One batch per scene frame. A second eligible camera in the same frame reuses the
        // published generation and must not dispatch again.
        internal bool TryUpdate(CommandBuffer cmd, int frame, in CameraData camera, RayTracingSceneResources scene, Material witness,
            int revision, int layers, System.Collections.Generic.IReadOnlyList<RayTracingMember> members,
            out RayTracingAccelerationStructure snapshot)
        {
            snapshot = null;
            if (m_Disposed || cmd == null) return false;
            if (m_UpdateCount > 0 && frame == m_LastFrame) return false;
            if (!scene.TryBuild(cmd, camera, true, m_Trace, witness, revision, layers, RayTracingRequests.GI,
                    members, out snapshot) || snapshot == null) return false;
            m_Scene = scene;
            m_Snapshot = snapshot;
            EnsureResources();
            m_LastFrame = frame;
            Record(cmd);
            ++m_UpdateCount;
            ++m_BatchVersion;
            return true;
        }

        void BuildBatch()
        {
            var chosen = new HashSet<uint>();
            int count = 0;
            while (count < m_BatchIndices.Length && m_PriorityQueue.Count > 0)
            {
                uint probe = m_PriorityQueue.Dequeue();
                if (!m_PrioritySet.Remove(probe) || !chosen.Add(probe)) continue;
                m_BatchIndices[count++] = probe;
            }
            int lastNormal = -1;
            for (int step = 0; count < m_BatchIndices.Length && step < m_Config.count; ++step)
            {
                int probe = (m_Rotation + step) % m_Config.count;
                if (!chosen.Add((uint)probe)) continue;
                m_BatchIndices[count++] = (uint)probe;
                lastNormal = probe;
            }
            if (lastNormal >= 0) m_Rotation = (lastNormal + 1) % m_Config.count;
        }

        void Record(CommandBuffer cmd)
        {
            using (new ProfilingScope(cmd, s_BatchSampler))
            {
            int publish = m_Publish, write = publish ^ 1;
            Configure();
            var cs = m_Update;
            bool scrollDelta = m_ScrollDelta != Vector3Int.zero;
            if (m_BatchVersion == 0)
            {
                var clearIrr = cs.FindKernel("ProbeClearIrr");
                cmd.SetComputeTextureParam(cs, clearIrr, s_IrrWrite, m_Irr[publish]);
                cmd.DispatchCompute(cs, clearIrr, m_Config.countX, m_Config.countZ, m_Config.countY);
                var clearDist = cs.FindKernel("ProbeClearDist");
                cmd.SetComputeTextureParam(cs, clearDist, s_DistWrite, m_Dist[publish]);
                cmd.DispatchCompute(cs, clearDist, m_Config.countX, m_Config.countZ, m_Config.countY);
            }
            else if (scrollDelta)
            {
                var clearIrr = cs.FindKernel("ProbeScrollClearIrr");
                cmd.SetComputeTextureParam(cs, clearIrr, s_IrrWrite, m_Irr[publish]);
                cmd.DispatchCompute(cs, clearIrr, m_Config.countX, m_Config.countZ, m_Config.countY);
                var clearDist = cs.FindKernel("ProbeScrollClearDist");
                cmd.SetComputeTextureParam(cs, clearDist, s_DistWrite, m_Dist[publish]);
                cmd.DispatchCompute(cs, clearDist, m_Config.countX, m_Config.countZ, m_Config.countY);
            }
            cmd.CopyTexture(m_Irr[publish], m_Irr[write]);
            cmd.CopyTexture(m_Dist[publish], m_Dist[write]);

            BuildBatch();
            m_Batch.SetData(m_BatchIndices);

            cmd.SetBufferData(m_Counters, m_ZeroCounters);
            cmd.SetBufferData(m_Updated, m_ZeroProbes);

            using (new ProfilingScope(cmd, s_TraceUpdateSampler))
            {
            int copy = cs.FindKernel("ProbeCopyState");
            BindCopyState(cmd, copy, publish, write);
            int probeGroups = (m_Config.count + 63) / 64;
            using (new ProfilingScope(cmd, s_CopyStateSampler))
                cmd.DispatchCompute(cs, copy, probeGroups, 1, 1);

            int prepare = cs.FindKernel("ProbePrepare");
            BindPrepare(cmd, prepare, publish);
            int rayCount = m_Config.budget * m_Config.raysPerProbe;
            int prepareGroups = (rayCount + 63) / 64;
            int prepareGroupsX = Mathf.Min(prepareGroups, MaxDispatchGroups);
            int prepareGroupsY = (prepareGroups + prepareGroupsX - 1) / prepareGroupsX;
            cs.SetInt("_GlxProbePrepareGroupsX", prepareGroupsX);
            using (new ProfilingScope(cmd, s_PrepareSampler))
                cmd.DispatchCompute(cs, prepare, prepareGroupsX, prepareGroupsY, 1);

            cmd.SetRayTracingShaderPass(m_Trace, "GlxDXR");
            cmd.SetRayTracingAccelerationStructure(m_Trace, s_Scene, m_Snapshot);
            cmd.SetRayTracingBufferParam(m_Trace, s_Rays, m_Rays);
            cmd.SetRayTracingBufferParam(m_Trace, s_Results, m_Results);
            cmd.SetRayTracingBufferParam(m_Trace, s_Counters, m_Counters);
            m_Scene.BindLights(cmd, m_Trace);
            // Directional environment for escaped radiance rays. The per-camera
            // _GlossyEnvironmentCubeMap global is recorded into the camera command buffer after
            // this batch executes, so bind the default reflection cube to this dispatch instead.
            var sky = ReflectionProbe.defaultTexture;
            if (sky != null)
            {
                cmd.SetRayTracingTextureParam(m_Trace, s_SkyCube, new RenderTargetIdentifier(sky));
                cmd.SetRayTracingVectorParam(m_Trace, s_SkyCubeHDR, ReflectionProbe.defaultTextureHDRDecodeValues);
            }
            // The raster ambient probe carries RenderSettings.ambientIntensity, so a sky sample has to
            // carry it too or full probe coverage trades a boosted ambient for a dimmer one. Skybox
            // tint and exposure need no term: the default reflection cube is rendered from the skybox
            // material, so they are already in the sampled radiance.
            // Gradient, flat colour and custom ambient have no cube at all: the raster path evaluates
            // RenderSettings.ambientProbe, which already folds in whatever those modes use, so the miss
            // shader emits the radiance field that convolves back to that same SH.
            bool skyboxAmbient = RenderSettings.ambientMode == AmbientMode.Skybox;
            float skyScale = skyboxAmbient ? RenderSettings.ambientIntensity : 1f;
            cmd.SetRayTracingVectorParam(m_Trace, s_SkyScale, new Vector4(skyScale, skyScale, skyScale, 1f));
            cmd.SetRayTracingIntParam(m_Trace, s_SkyMode, skyboxAmbient ? 0 : 1);
            if (!skyboxAmbient)
                cmd.SetRayTracingVectorArrayParam(m_Trace, s_SkySH, BuildSkyRadianceSH());
            // The batch traces from the previously published offset/state, so the hit shader can
            // read that same generation for one 8-neighbour feedback query (never this batch's
            // write targets). First batch has no published generation.
            BindSnapshotGlobals(cmd, publish);
            if (scrollDelta) cmd.SetGlobalInt(s_SnapshotValid, 0);
            using (new ProfilingScope(cmd, s_TraceSampler))
                cmd.DispatchRays(m_Trace, "TraceProbeRays", (uint)rayCount, 1, 1, null);

            int irradiance = cs.FindKernel("ProbeIrradiance");
            BindConvolve(cmd, irradiance, publish);
            cmd.SetComputeTextureParam(cs, irradiance, s_IrrWrite, m_Irr[write]);
            cmd.SetComputeTextureParam(cs, irradiance, s_IrrPrev, m_Irr[publish]);
            using (new ProfilingScope(cmd, s_IrradianceSampler))
                cmd.DispatchCompute(cs, irradiance, 1, 1, m_Config.budget);

            int distance = cs.FindKernel("ProbeDistance");
            BindConvolve(cmd, distance, publish);
            cmd.SetComputeTextureParam(cs, distance, s_DistWrite, m_Dist[write]);
            cmd.SetComputeTextureParam(cs, distance, s_DistPrev, m_Dist[publish]);
            using (new ProfilingScope(cmd, s_DistanceSampler))
                cmd.DispatchCompute(cs, distance, 1, 1, m_Config.budget);
            }

            using (new ProfilingScope(cmd, s_MaintainSampler))
            {
            // Without a maintenance prefix ProbeMaintain has no input: relocation and classification
            // are off, and the copied state already carries the published offsets.
            if (fixedRays != 0)
            {
                int maintain = cs.FindKernel("ProbeMaintain");
                BindMaintain(cmd, maintain, publish);
                using (new ProfilingScope(cmd, s_MaintainProbeSampler))
                    cmd.DispatchCompute(cs, maintain, (m_Config.budget + 63) / 64, 1, 1);
            }

            int masks = cs.FindKernel("ProbePublishMask");
            BindMasks(cmd, masks, publish);
            using (new ProfilingScope(cmd, s_PublishMaskSampler))
                cmd.DispatchCompute(cs, masks, (m_Config.budget + 63) / 64, 1, 1);
            }

            m_Publish = write;
            m_ScrollDelta = Vector3Int.zero;
            }
        }

        void BindCopyState(CommandBuffer cmd, int kernel, int publish, int write)
        {
            cmd.SetComputeBufferParam(m_Update, kernel, s_Data, m_Data[publish]);
            cmd.SetComputeBufferParam(m_Update, kernel, s_DataNext, m_Data[write]);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Published, m_Published[publish]);
            cmd.SetComputeBufferParam(m_Update, kernel, s_PublishedNext, m_Published[write]);
        }

        void BindPrepare(CommandBuffer cmd, int kernel, int publish)
        {
            cmd.SetComputeBufferParam(m_Update, kernel, s_Rays, m_Rays);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Counters, m_Counters);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Data, m_Data[publish]);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Batch, m_Batch);
        }

        void BindConvolve(CommandBuffer cmd, int kernel, int publish)
        {
            cmd.SetComputeBufferParam(m_Update, kernel, s_Rays, m_Rays);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Results, m_Results);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Data, m_Data[publish]);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Published, m_Published[publish]);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Updated, m_Updated);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Batch, m_Batch);
        }

        void BindMaintain(CommandBuffer cmd, int kernel, int publish)
        {
            cmd.SetComputeBufferParam(m_Update, kernel, s_Rays, m_Rays);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Results, m_Results);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Data, m_Data[publish]);
            cmd.SetComputeBufferParam(m_Update, kernel, s_DataNext, m_Data[publish ^ 1]);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Batch, m_Batch);
        }

        void BindSnapshotGlobals(CommandBuffer cmd, int publish)
        {
            var irr = m_Irr[publish];
            var dist = m_Dist[publish];
            cmd.SetGlobalTexture(s_IrrSnapshot, irr);
            cmd.SetGlobalTexture(s_DistSnapshot, dist);
            cmd.SetGlobalBuffer(s_StateSnapshot, m_Data[publish]);
            cmd.SetGlobalBuffer(s_PublishedSnapshot, m_Published[publish]);
            cmd.SetGlobalVector(s_IrrSize, new Vector4(irr.width, irr.height, 1f / irr.width, 1f / irr.height));
            cmd.SetGlobalVector(s_DistSize, new Vector4(dist.width, dist.height, 1f / dist.width, 1f / dist.height));
            cmd.SetGlobalInt(s_CountX, m_Config.countX);
            cmd.SetGlobalInt(s_CountY, m_Config.countY);
            cmd.SetGlobalInt(s_CountZ, m_Config.countZ);
            cmd.SetGlobalVector(s_Origin, m_AnchorOrigin);
            cmd.SetGlobalInt(s_ScrollX, m_Scroll.x);
            cmd.SetGlobalInt(s_ScrollY, m_Scroll.y);
            cmd.SetGlobalInt(s_ScrollZ, m_Scroll.z);
            cmd.SetGlobalVector(s_Spacing, m_Config.spacing);
            var rotation = m_Config.rotation;
            cmd.SetGlobalVector(s_Rotation, new Vector4(rotation.x, rotation.y, rotation.z, rotation.w));
            cmd.SetGlobalFloat(s_NormalBias, m_NormalBias);
            cmd.SetGlobalFloat(s_ViewBias, m_ViewBias);
            // "Published" means a whole generation exists; the per-probe mask still gates lookups.
            cmd.SetGlobalInt(s_SnapshotValid, m_BatchVersion > 0 ? 1 : 0);
            cmd.SetGlobalInt(s_FeedbackEnabled, m_Config.feedback ? 1 : 0);
            cmd.SetGlobalFloat(s_FeedbackCap, m_Config.feedbackAlbedoCap);
        }

        // Consumer binding of the published generation. Returns false before the first batch has
        // published anything, so the material keeps the exact baked-GI path.
        internal bool BindPublishedGlobals(CommandBuffer cmd)
        {
            if (cmd == null || !m_Allocated || m_BatchVersion == 0) return false;
            BindSnapshotGlobals(cmd, m_Publish);
            return true;
        }

        static readonly Vector4[] s_SkyRadianceSH = new Vector4[7];

        // Radiance field whose clamped-cosine convolution reproduces RenderSettings.ambientProbe, packed
        // in the unity_SHAr..unity_SHC layout SampleSH9 evaluates. The stored probe is already convolved
        // with Unity's per-band coefficients {1, 2/3, 1/4} (kClampedCosineCoefs), so each band is scaled
        // by its reciprocal. The shader basis has no (3z^2 - 1) term, so the z^2 slot takes 3x the
        // deconvolved L20 coefficient and the constant slot gives that coefficient back.
        static Vector4[] BuildSkyRadianceSH()
        {
            SphericalHarmonicsL2 probe = RenderSettings.ambientProbe;
            for (int c = 0; c < 3; ++c)
            {
                float l20 = 4f * probe[c, 6];
                s_SkyRadianceSH[c] = new Vector4(
                    1.5f * probe[c, 3], 1.5f * probe[c, 1], 1.5f * probe[c, 2], probe[c, 0] - l20);
                s_SkyRadianceSH[3 + c] = new Vector4(
                    4f * probe[c, 4], 4f * probe[c, 5], 3f * l20, 4f * probe[c, 7]);
            }
            s_SkyRadianceSH[6] = new Vector4(4f * probe[0, 8], 4f * probe[1, 8], 4f * probe[2, 8], 0f);
            return s_SkyRadianceSH;
        }

        void BindMasks(CommandBuffer cmd, int kernel, int publish)
        {
            cmd.SetComputeBufferParam(m_Update, kernel, s_Published, m_Published[publish]);
            cmd.SetComputeBufferParam(m_Update, kernel, s_PublishedNext, m_Published[publish ^ 1]);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Updated, m_Updated);
            cmd.SetComputeBufferParam(m_Update, kernel, s_Batch, m_Batch);
        }

        void EnsureResources()
        {
            if (m_Allocated) return;
            m_Allocated = true;
            m_Irr = new[]
            {
                NewAtlas(m_Config.countX * IrrTile, m_Config.countZ * IrrTile, m_Config.countY, GraphicsFormat.R16G16B16A16_SFloat),
                NewAtlas(m_Config.countX * IrrTile, m_Config.countZ * IrrTile, m_Config.countY, GraphicsFormat.R16G16B16A16_SFloat)
            };
            m_Dist = new[]
            {
                NewAtlas(m_Config.countX * DistTile, m_Config.countZ * DistTile, m_Config.countY, GraphicsFormat.R16G16_SFloat),
                NewAtlas(m_Config.countX * DistTile, m_Config.countZ * DistTile, m_Config.countY, GraphicsFormat.R16G16_SFloat)
            };
            m_Data = new[] { NewData(), NewData() };
            m_Published = new[] { NewPublished(), NewPublished() };
            m_Updated = new ComputeBuffer(m_Config.count, sizeof(uint));
            m_Batch = new ComputeBuffer(m_Config.budget, sizeof(uint));
            m_Rays = new ComputeBuffer(m_Config.budget * m_Config.raysPerProbe, 48);
            m_Results = new ComputeBuffer(m_Config.budget * m_Config.raysPerProbe, 24);
            m_Counters = new ComputeBuffer(CounterCount, sizeof(uint));
        }

        ComputeBuffer NewData()
        {
            var buffer = new ComputeBuffer(m_Config.count, 16);
            buffer.SetData(m_InitialData);
            return buffer;
        }

        ComputeBuffer NewPublished()
        {
            var buffer = new ComputeBuffer(m_Config.count, sizeof(uint));
            buffer.SetData(m_ZeroProbes);
            return buffer;
        }

        static RenderTexture NewAtlas(int width, int height, int depth, GraphicsFormat format)
        {
            var descriptor = new RenderTextureDescriptor(width, height, format, 0)
            {
                dimension = TextureDimension.Tex2DArray, volumeDepth = depth, enableRandomWrite = true, msaaSamples = 1,
                useMipMap = false, sRGB = false
            };
            var texture = new RenderTexture(descriptor)
            {
                name = "G2 probe atlas", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
                // Only managed code holds the atlas, so an unused-asset unload (e.g. building while in
                // Play Mode) would destroy it underneath the producer.
                hideFlags = HideFlags.HideAndDontSave
            };
            texture.Create();
            return texture;
        }

        void Configure()
        {
            var cs = m_Update;
            cs.SetInt("_GlxProbeBudget", m_Config.budget);
            cs.SetInt("_GlxProbeRaysPerProbe", m_Config.raysPerProbe);
            cs.SetInt("_GlxProbeFixedRays", fixedRays);
            // The frame index only seeds the direction randomisation; freezing removes the rotation
            // so every batch traces the same directions.
            cs.SetInt("_GlxProbeFrame", m_BatchVersion);
            cs.SetInt("_GlxProbeRotate", m_Config.freezeDirections ? 0 : 1);
            cs.SetInt("_GlxProbeCountX", m_Config.countX);
            cs.SetInt("_GlxProbeCountY", m_Config.countY);
            cs.SetInt("_GlxProbeCountZ", m_Config.countZ);
            cs.SetInt("_GlxProbeCount", m_Config.count);
            cs.SetVector("_GlxProbeOrigin", m_AnchorOrigin);
            cs.SetVector("_GlxProbeSpacing", m_Config.spacing);
            cs.SetInt("_GlxProbeScrollX", m_Scroll.x);
            cs.SetInt("_GlxProbeScrollY", m_Scroll.y);
            cs.SetInt("_GlxProbeScrollZ", m_Scroll.z);
            cs.SetInt("_GlxProbeScrollDeltaX", m_ScrollDelta.x);
            cs.SetInt("_GlxProbeScrollDeltaY", m_ScrollDelta.y);
            cs.SetInt("_GlxProbeScrollDeltaZ", m_ScrollDelta.z);
            var q = m_Config.rotation;
            cs.SetVector("_GlxProbeRotation", new Vector4(q.x, q.y, q.z, q.w));
            cs.SetFloat("_GlxProbeTMin", m_Config.tMin);
            cs.SetFloat("_GlxProbeTMax", m_Config.tMax);
            cs.SetFloat("_GlxProbePreviousWeight", m_Config.previousWeight);
            // The kernel normalizes the relocation offset by the per-axis spacing before the bound
            // test, so the limit is the reference's normalized 0.45, not a world-space distance.
            cs.SetFloat("_GlxProbeRelocationLimit", m_Config.relocationLimit);
            // Both values are world units. Keep the clearance at least as large as the view bias so
            // the biased lookup stays outside the surface relocation avoids. probeViewBias stays
            // live; only a change to probeMinFrontDistance (producer config identity) rebuilds the
            // atlas.
            cs.SetFloat("_GlxProbeMinFront",
                Mathf.Max(Mathf.Max(0f, m_Config.minFrontDistance), m_ViewBias));
            cs.SetFloat("_GlxProbeInsideBackface", m_Config.insideBackfaceFraction);
            cs.SetFloat("_GlxProbeMomentCap", m_Config.spacing.magnitude * m_Config.momentCap);
            cs.SetInt("_GlxProbeRelocate", m_Config.relocation ? 1 : 0);
            cs.SetInt("_GlxProbeClassify", m_Config.classification ? 1 : 0);
        }

        public void Dispose()
        {
            if (m_Disposed) return;
            m_Disposed = true;
            if (m_Irr != null) foreach (var t in m_Irr) if (t) { t.Release(); CoreUtils.Destroy(t); }
            if (m_Dist != null) foreach (var t in m_Dist) if (t) { t.Release(); CoreUtils.Destroy(t); }
            if (m_Data != null) foreach (var b in m_Data) b?.Release();
            if (m_Published != null) foreach (var b in m_Published) b?.Release();
            m_Updated?.Release();
            m_Batch?.Release();
            m_Rays?.Release();
            m_Results?.Release();
            m_Counters?.Release();
            m_Irr = null; m_Dist = null; m_Data = null; m_Published = null;
            m_Updated = m_Batch = m_Rays = m_Results = m_Counters = null;
        }
    }
}
