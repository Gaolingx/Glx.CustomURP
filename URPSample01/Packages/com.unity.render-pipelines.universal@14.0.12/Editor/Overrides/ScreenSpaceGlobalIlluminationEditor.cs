using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal
{
    [CanEditMultipleObjects]
    [CustomEditor(typeof(ScreenSpaceGlobalIllumination))]
    sealed class ScreenSpaceGlobalIlluminationEditor : VolumeComponentEditor
    {
        SerializedDataParameter m_Enabled;
        SerializedDataParameter m_Quality;
        SerializedDataParameter m_RayMiss;
        SerializedDataParameter m_FullResolution;
        SerializedDataParameter m_MaxRaySteps;
        SerializedDataParameter m_DepthBufferThickness;
        SerializedDataParameter m_Intensity;
        SerializedDataParameter m_TemporalAccumulation;
        SerializedDataParameter m_Denoise;
        SerializedDataParameter m_DenoiserRadius;
        SerializedDataParameter m_SecondDenoiserPass;
        SerializedDataParameter m_HalfResolutionDenoiser;
        SerializedDataParameter m_BilateralUpsample;

        public override void OnEnable()
        {
            var properties = new PropertyFetcher<ScreenSpaceGlobalIllumination>(serializedObject);
            m_Enabled = Unpack(properties.Find(x => x.enabled));
            m_Quality = Unpack(properties.Find(x => x.quality));
            m_RayMiss = Unpack(properties.Find(x => x.rayMiss));
            m_FullResolution = Unpack(properties.Find(x => x.fullResolution));
            m_MaxRaySteps = Unpack(properties.Find(x => x.maxRaySteps));
            m_DepthBufferThickness = Unpack(properties.Find(x => x.depthBufferThickness));
            m_Intensity = Unpack(properties.Find(x => x.intensity));
            m_TemporalAccumulation = Unpack(properties.Find(x => x.temporalAccumulation));
            m_Denoise = Unpack(properties.Find(x => x.denoise));
            m_DenoiserRadius = Unpack(properties.Find(x => x.denoiserRadius));
            m_SecondDenoiserPass = Unpack(properties.Find(x => x.secondDenoiserPass));
            m_HalfResolutionDenoiser = Unpack(properties.Find(x => x.halfResolutionDenoiser));
            m_BilateralUpsample = Unpack(properties.Find(x => x.bilateralUpsample));
            base.OnEnable();
        }

        public override void OnInspectorGUI()
        {
            PropertyField(m_Enabled);
            int previousQuality = m_Quality.value.intValue;
            bool mixedQuality = m_Quality.value.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            PropertyField(m_Quality);
            if (EditorGUI.EndChangeCheck() && !m_Quality.value.hasMultipleDifferentValues
                && (mixedQuality || previousQuality != m_Quality.value.intValue))
                ApplyPreset((ScreenSpaceLightingQuality)m_Quality.value.intValue);

            PropertyField(m_RayMiss);
            PropertyField(m_DepthBufferThickness);
            PropertyField(m_Intensity);
            EditorGUI.BeginChangeCheck();
            PropertyField(m_FullResolution);
            PropertyField(m_MaxRaySteps);
            PropertyField(m_TemporalAccumulation);
            PropertyField(m_Denoise);
            if (m_Denoise.value.boolValue || m_Denoise.value.hasMultipleDifferentValues)
            {
                PropertyField(m_DenoiserRadius);
                PropertyField(m_HalfResolutionDenoiser, EditorGUIUtility.TrTextContent("Fast Denoiser", "Uses four filter samples instead of sixteen and adds a gather pass. Applies at either trace resolution."));
                if (m_TemporalAccumulation.value.boolValue || m_TemporalAccumulation.value.hasMultipleDifferentValues)
                    PropertyField(m_SecondDenoiserPass);
            }
            if (!m_FullResolution.value.boolValue || m_FullResolution.value.hasMultipleDifferentValues)
                PropertyField(m_BilateralUpsample);
            if (EditorGUI.EndChangeCheck())
            {
                m_Quality.value.intValue = (int)ScreenSpaceLightingQuality.Custom;
                m_Quality.overrideState.boolValue = true;
            }
        }

        internal void ApplyPreset(ScreenSpaceLightingQuality quality)
        {
            if (quality == ScreenSpaceLightingQuality.Custom)
                return;
            m_Quality.value.intValue = (int)quality;
            m_Quality.overrideState.boolValue = true;
            Set(m_TemporalAccumulation, true);
            switch (quality)
            {
                case ScreenSpaceLightingQuality.Low:
                    Set(m_FullResolution, false);
                    Set(m_MaxRaySteps, 16);
                    Set(m_Denoise, true);
                    Set(m_DenoiserRadius, 0.45f);
                    Set(m_SecondDenoiserPass, false);
                    Set(m_HalfResolutionDenoiser, true);
                    Set(m_BilateralUpsample, true);
                    break;
                case ScreenSpaceLightingQuality.Medium:
                    Set(m_FullResolution, false);
                    Set(m_MaxRaySteps, 32);
                    Set(m_Denoise, true);
                    Set(m_DenoiserRadius, 0.6f);
                    Set(m_SecondDenoiserPass, true);
                    Set(m_HalfResolutionDenoiser, false);
                    Set(m_BilateralUpsample, true);
                    break;
                case ScreenSpaceLightingQuality.High:
                    Set(m_FullResolution, true);
                    Set(m_MaxRaySteps, 64);
                    Set(m_Denoise, true);
                    Set(m_DenoiserRadius, 0.75f);
                    Set(m_SecondDenoiserPass, true);
                    Set(m_HalfResolutionDenoiser, false);
                    Set(m_BilateralUpsample, true);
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

        static void Set(SerializedDataParameter parameter, float value)
        {
            parameter.overrideState.boolValue = true;
            parameter.value.floatValue = value;
        }
    }
}
