using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal
{
    [CanEditMultipleObjects]
    [CustomEditor(typeof(ScreenSpaceReflection))]
    sealed class ScreenSpaceReflectionEditor : VolumeComponentEditor
    {
        SerializedDataParameter m_Enabled;
        SerializedDataParameter m_EnabledTransparent;
        SerializedDataParameter m_Quality;
        SerializedDataParameter m_Algorithm;
        SerializedDataParameter m_FullResolution;
        SerializedDataParameter m_MinSmoothness;
        SerializedDataParameter m_SmoothnessFadeStart;
        SerializedDataParameter m_DepthBufferThickness;
        SerializedDataParameter m_ScreenFadeDistance;
        SerializedDataParameter m_RayMaxIterations;
        SerializedDataParameter m_MixedRayMaxIterations;
        SerializedDataParameter m_ReflectSky;
        SerializedDataParameter m_RayLength;
        SerializedDataParameter m_Intensity;
        SerializedDataParameter m_BiasFactor;
        SerializedDataParameter m_AccumulationFactor;
        SerializedDataParameter m_SpeedRejectionParam;
        SerializedDataParameter m_SpeedRejectionScalerFactor;
        SerializedDataParameter m_SpeedSmoothReject;
        SerializedDataParameter m_SpeedSurfaceOnly;
        SerializedDataParameter m_SpeedTargetOnly;
        SerializedDataParameter m_EnableWorldSpeedRejection;
        SerializedDataParameter m_Denoise;
        SerializedDataParameter m_DenoiserRadius;
        SerializedDataParameter m_AffectSmoothSurfaces;
        SerializedDataParameter m_SingleReflectionBounce;

        public override void OnEnable()
        {
            var properties = new PropertyFetcher<ScreenSpaceReflection>(serializedObject);
            m_Enabled = Unpack(properties.Find(x => x.enabled));
            m_EnabledTransparent = Unpack(properties.Find(x => x.enabledTransparent));
            m_Quality = Unpack(properties.Find(x => x.quality));
            m_Algorithm = Unpack(properties.Find(x => x.usedAlgorithm));
            m_FullResolution = Unpack(properties.Find(x => x.fullResolution));
            m_MinSmoothness = Unpack(properties.Find(x => x.minSmoothness));
            m_SmoothnessFadeStart = Unpack(properties.Find(x => x.smoothnessFadeStart));
            m_DepthBufferThickness = Unpack(properties.Find(x => x.depthBufferThickness));
            m_ScreenFadeDistance = Unpack(properties.Find(x => x.screenFadeDistance));
            m_RayMaxIterations = Unpack(properties.Find(x => x.rayMaxIterations));
            m_MixedRayMaxIterations = Unpack(properties.Find(x => x.mixedRayMaxIterations));
            m_ReflectSky = Unpack(properties.Find(x => x.reflectSky));
            m_RayLength = Unpack(properties.Find(x => x.rayLength));
            m_Intensity = Unpack(properties.Find(x => x.intensity));
            m_BiasFactor = Unpack(properties.Find(x => x.biasFactor));
            m_AccumulationFactor = Unpack(properties.Find(x => x.accumulationFactor));
            m_SpeedRejectionParam = Unpack(properties.Find(x => x.speedRejectionParam));
            m_SpeedRejectionScalerFactor = Unpack(properties.Find(x => x.speedRejectionScalerFactor));
            m_SpeedSmoothReject = Unpack(properties.Find(x => x.speedSmoothReject));
            m_SpeedSurfaceOnly = Unpack(properties.Find(x => x.speedSurfaceOnly));
            m_SpeedTargetOnly = Unpack(properties.Find(x => x.speedTargetOnly));
            m_EnableWorldSpeedRejection = Unpack(properties.Find(x => x.enableWorldSpeedRejection));
            m_Denoise = Unpack(properties.Find(x => x.denoise));
            m_DenoiserRadius = Unpack(properties.Find(x => x.denoiserRadius));
            m_AffectSmoothSurfaces = Unpack(properties.Find(x => x.affectSmoothSurfaces));
            m_SingleReflectionBounce = Unpack(properties.Find(x => x.singleReflectionBounce));
            base.OnEnable();
        }

        public override void OnInspectorGUI()
        {
            PropertyField(m_Enabled);
            PropertyField(m_EnabledTransparent);
            int previousQuality = m_Quality.value.intValue;
            bool mixedQuality = m_Quality.value.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            PropertyField(m_Quality);
            if (EditorGUI.EndChangeCheck() && !m_Quality.value.hasMultipleDifferentValues
                && (mixedQuality || previousQuality != m_Quality.value.intValue))
                ApplyPreset((ScreenSpaceLightingQuality)m_Quality.value.intValue);

            GetTracingModes(out bool rayTracing, out bool mixed);
            PropertyField(m_Algorithm, EditorGUIUtility.TrTextContent("Algorithm", "Screen-space algorithm. Also selects the fallback when hardware ray tracing is unavailable."));
            PropertyField(m_MinSmoothness);
            PropertyField(m_SmoothnessFadeStart);
            PropertyField(m_DepthBufferThickness);
            PropertyField(m_ScreenFadeDistance);
            PropertyField(m_ReflectSky);
            PropertyField(m_Intensity);
            if (rayTracing)
                PropertyField(m_RayLength);

            EditorGUI.BeginChangeCheck();
            PropertyField(m_FullResolution);
            PropertyField(m_RayMaxIterations, EditorGUIUtility.TrTextContent("Max Ray Steps"));
            if (mixed)
                PropertyField(m_MixedRayMaxIterations, EditorGUIUtility.TrTextContent("Mixed Max Ray Steps"));
            bool pbr = m_Algorithm.value.intValue == (int)ScreenSpaceReflectionAlgorithm.PBRAccumulation
                || m_Algorithm.value.hasMultipleDifferentValues;
            if (pbr || rayTracing)
                PropertyField(m_Denoise);
            if (rayTracing && (m_Denoise.value.boolValue || m_Denoise.value.hasMultipleDifferentValues))
                PropertyField(m_DenoiserRadius);
            if (EditorGUI.EndChangeCheck())
            {
                m_Quality.value.intValue = (int)ScreenSpaceLightingQuality.Custom;
                m_Quality.overrideState.boolValue = true;
            }

            if (pbr && (m_Denoise.value.boolValue || m_Denoise.value.hasMultipleDifferentValues))
            {
                PropertyField(m_AccumulationFactor);
                PropertyField(m_EnableWorldSpeedRejection, EditorGUIUtility.TrTextContent("World Space Speed Rejection"));
                if (BeginAdditionalPropertiesScope())
                {
                    PropertyField(m_SpeedRejectionParam, EditorGUIUtility.TrTextContent("Speed Rejection"));
                    if (m_EnableWorldSpeedRejection.value.boolValue || m_EnableWorldSpeedRejection.value.hasMultipleDifferentValues)
                    {
                        PropertyField(m_SpeedRejectionScalerFactor);
                        PropertyField(m_SpeedSmoothReject, EditorGUIUtility.TrTextContent("Speed Smooth Rejection"));
                    }
                    PropertyField(m_SpeedSurfaceOnly, EditorGUIUtility.TrTextContent("Speed From Reflecting Surface"));
                    PropertyField(m_SpeedTargetOnly, EditorGUIUtility.TrTextContent("Speed From Reflected Surface"));
                }
                EndAdditionalPropertiesScope();
            }
            if (pbr || rayTracing)
            {
                if (BeginAdditionalPropertiesScope())
                    PropertyField(m_BiasFactor, EditorGUIUtility.TrTextContent("Roughness Bias"));
                EndAdditionalPropertiesScope();
            }
            if (rayTracing && (m_Denoise.value.boolValue || m_Denoise.value.hasMultipleDifferentValues))
            {
                PropertyField(m_AffectSmoothSurfaces);
                PropertyField(m_SingleReflectionBounce, EditorGUIUtility.TrTextContent("Roughness Based Denoiser Radius"));
            }
        }

        internal static void GetTracingModes(out bool rayTracing, out bool mixed)
        {
            rayTracing = false;
            mixed = false;
            var asset = GraphicsSettings.currentRenderPipeline as UniversalRenderPipelineAsset;
            if (asset == null)
                return;
            foreach (var renderer in asset.m_RendererDataList)
            {
                if (renderer == null)
                    continue;
                foreach (var feature in renderer.rendererFeatures)
                {
                    if (!(feature is ScreenSpaceLightingRendererFeature lighting) || !lighting.isActive)
                        continue;
                    rayTracing |= lighting.settings.rayTracingReflections;
                    mixed |= lighting.settings.rayTracingReflections
                        && lighting.settings.ssrTracingMode == SsrTracingMode.ScreenSpaceFirst;
                }
            }
        }

        internal void ApplyPreset(ScreenSpaceLightingQuality quality)
        {
            if (quality == ScreenSpaceLightingQuality.Custom)
                return;
            m_Quality.value.intValue = (int)quality;
            m_Quality.overrideState.boolValue = true;
            switch (quality)
            {
                case ScreenSpaceLightingQuality.Low:
                    Set(m_FullResolution, false);
                    Set(m_RayMaxIterations, 32);
                    Set(m_MixedRayMaxIterations, 24);
                    Set(m_Denoise, true);
                    Set(m_DenoiserRadius, 4);
                    break;
                case ScreenSpaceLightingQuality.Medium:
                    Set(m_FullResolution, false);
                    Set(m_RayMaxIterations, 64);
                    Set(m_MixedRayMaxIterations, 48);
                    Set(m_Denoise, true);
                    Set(m_DenoiserRadius, 8);
                    break;
                case ScreenSpaceLightingQuality.High:
                    Set(m_FullResolution, true);
                    Set(m_RayMaxIterations, 128);
                    Set(m_MixedRayMaxIterations, 96);
                    Set(m_Denoise, true);
                    Set(m_DenoiserRadius, 12);
                    break;
            }
        }

        static void Set(SerializedDataParameter parameter, bool value)
        {
            parameter.overrideState.boolValue = true;
            parameter.value.boolValue = value;
        }

        static void Set(SerializedDataParameter parameter, int value)
        {
            parameter.overrideState.boolValue = true;
            parameter.value.intValue = value;
        }
    }
}
