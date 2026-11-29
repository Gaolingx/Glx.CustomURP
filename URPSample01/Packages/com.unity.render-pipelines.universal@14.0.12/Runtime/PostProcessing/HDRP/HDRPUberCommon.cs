using UnityEngine.Experimental.Rendering;

namespace UnityEngine.Rendering.Universal
{
    // HDRP 14.0.12 UberPost parameter packing for the effects that differ from URP:
    // spectral chromatic aberration and the HDRP vignette (procedural roundness + masked).
    // Lens distortion already uses the same packing and shader math in URP.
    internal static class HDRPUberCommon
    {
        public static readonly int _ChromaSpectralLut = Shader.PropertyToID("_ChromaSpectralLut");
        public static readonly int _ChromaHDRP_Params = Shader.PropertyToID("_ChromaHDRP_Params");
        public static readonly int _Chroma_HDRP = Shader.PropertyToID("_Chroma_HDRP");
        public static readonly int _Vignette_HDRP = Shader.PropertyToID("_Vignette_HDRP");
        public static readonly int _VignetteHDRP_Params1 = Shader.PropertyToID("_VignetteHDRP_Params1");
        public static readonly int _VignetteHDRP_Params2 = Shader.PropertyToID("_VignetteHDRP_Params2");
        public static readonly int _VignetteColor = Shader.PropertyToID("_VignetteColor");
        public static readonly int _VignetteMask = Shader.PropertyToID("_VignetteMask");

        static Texture2D s_SpectralLut;

        public static void SetupChromaticAberration(Material material, ChromaticAberration chromaticAberration)
        {
            var spectralLut = chromaticAberration.spectralLut.value != null
                ? chromaticAberration.spectralLut.value
                : GetSpectralLut();

            material.SetTexture(_ChromaSpectralLut, spectralLut);
            material.SetVector(_ChromaHDRP_Params, new Vector4(
                chromaticAberration.intensity.value * 0.05f,
                chromaticAberration.maxSamples.value,
                0f,
                0f));
            material.SetFloat(_Chroma_HDRP, 1f);
        }

        public static void ResetChromaticAberration(Material material)
        {
            material.SetFloat(_Chroma_HDRP, 0f);
        }

        public static void SetupVignette(Material material, Vignette vignette)
        {
            var color = vignette.color.value;
            Vector4 params1;
            Vector4 params2;
            Texture mask;

            if (vignette.mode.value == VignetteMode.Procedural)
            {
                float roundness = (1f - vignette.roundness.value) * 6f + vignette.roundness.value;
                params1 = new Vector4(vignette.center.value.x, vignette.center.value.y, 0f, 0f);
                params2 = new Vector4(
                    vignette.intensity.value * 3f,
                    vignette.smoothness.value * 5f,
                    roundness,
                    vignette.rounded.value ? 1f : 0f);
                mask = Texture2D.blackTexture;
            }
            else
            {
                color.a = Mathf.Clamp01(vignette.opacity.value);
                params1 = new Vector4(0f, 0f, 1f, 0f);
                params2 = Vector4.zero;
                mask = vignette.mask.value != null ? vignette.mask.value : Texture2D.blackTexture;
            }

            material.SetVector(_VignetteHDRP_Params1, params1);
            material.SetVector(_VignetteHDRP_Params2, params2);
            material.SetVector(_VignetteColor, color);
            material.SetTexture(_VignetteMask, mask);
            material.SetFloat(_Vignette_HDRP, 1f);
        }

        public static void ResetVignette(Material material)
        {
            material.SetFloat(_Vignette_HDRP, 0f);
        }

        static Texture2D GetSpectralLut()
        {
            if (s_SpectralLut == null)
            {
                s_SpectralLut = new Texture2D(3, 1, GraphicsFormat.R8G8B8A8_SRGB, TextureCreationFlags.None)
                {
                    name = "Chromatic Aberration Spectral LUT",
                    filterMode = FilterMode.Bilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    anisoLevel = 0,
                    hideFlags = HideFlags.DontSave,
                };
                s_SpectralLut.SetPixels(new[] { Color.red, Color.green, Color.blue });
                s_SpectralLut.Apply();
            }

            return s_SpectralLut;
        }
    }
}
