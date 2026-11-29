using System;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>
    /// The mode the render pipeline uses to display the vignette effect.
    /// </summary>
    public enum VignetteMode
    {
        /// <summary>
        /// Controls the position, shape, and intensity of the vignette.
        /// </summary>
        Procedural,

        /// <summary>
        /// Uses a texture mask to create a custom, irregular vignette effect.
        /// </summary>
        Masked,
    }

    /// <summary>
    /// A <c>VolumeParameter</c> that holds a <c>VignetteMode</c> value.
    /// </summary>
    [Serializable]
    public sealed class VignetteModeParameter : VolumeParameter<VignetteMode>
    {
        /// <summary>
        /// Creates a new <c>VignetteModeParameter</c> instance.
        /// </summary>
        /// <param name="value">The initial value to store in the parameter.</param>
        /// <param name="overrideState">The initial override state for the parameter.</param>
        public VignetteModeParameter(VignetteMode value, bool overrideState = false) : base(value, overrideState) { }
    }

    /// <summary>
    /// A volume component that holds settings for the Vignette effect.
    /// </summary>
    [Serializable, VolumeComponentMenuForRenderPipeline("Post-processing/Vignette", typeof(UniversalRenderPipeline))]
    [URPHelpURL("post-processing-vignette")]
    public sealed class Vignette : VolumeComponent, IPostProcessComponent
    {
        /// <summary>
        /// Specifies the mode used to display the vignette effect.
        /// </summary>
        [Tooltip("Specifies the mode used to display the vignette effect.")]
        public VignetteModeParameter mode = new VignetteModeParameter(VignetteMode.Procedural);

        /// <summary>
        /// Specifies the color of the vignette.
        /// </summary>
        [Tooltip("Vignette color.")]
        public ColorParameter color = new ColorParameter(Color.black, false, false, true);

        /// <summary>
        /// Sets the center point for the vignette.
        /// </summary>
        [Tooltip("Sets the vignette center point (screen center is [0.5,0.5]).")]
        public Vector2Parameter center = new Vector2Parameter(new Vector2(0.5f, 0.5f));

        /// <summary>
        /// Controls the strength of the vignette effect.
        /// </summary>
        [Tooltip("Amount of vignetting on screen.")]
        public ClampedFloatParameter intensity = new ClampedFloatParameter(0f, 0f, 1f);

        /// <summary>
        /// Controls the smoothness of the vignette borders.
        /// </summary>
        [Tooltip("Smoothness of the vignette borders.")]
        public ClampedFloatParameter smoothness = new ClampedFloatParameter(0.2f, 0.01f, 1f);

        /// <summary>
        /// Controls how round the vignette is, lower values result in a more square vignette.
        /// </summary>
        [Tooltip("Should the vignette be perfectly round or be dependent on the current aspect ratio?")]
        public BoolParameter rounded = new BoolParameter(false);

        /// <summary>
        /// Controls how round the vignette is, lower values result in a more square vignette.
        /// </summary>
        [Tooltip("Controls how round the vignette is. Lower values result in a more square vignette.")]
        public ClampedFloatParameter roundness = new ClampedFloatParameter(1f, 0f, 1f);

        /// <summary>
        /// Specifies a black and white mask Texture to use as the vignette.
        /// </summary>
        [Tooltip("Specifies a black and white mask Texture to use as the vignette.")]
        public Texture2DParameter mask = new Texture2DParameter(null);

        /// <summary>
        /// Controls the opacity of the mask vignette.
        /// </summary>
        [Range(0f, 1f), Tooltip("Controls the opacity of the mask vignette.")]
        public ClampedFloatParameter opacity = new ClampedFloatParameter(1f, 0f, 1f);

        /// <inheritdoc/>
        public bool IsActive()
        {
            return (mode.value == VignetteMode.Procedural && intensity.value > 0f)
                || (mode.value == VignetteMode.Masked && opacity.value > 0f && mask.value != null);
        }

        /// <inheritdoc/>
        public bool IsTileCompatible() => true;
    }
}
