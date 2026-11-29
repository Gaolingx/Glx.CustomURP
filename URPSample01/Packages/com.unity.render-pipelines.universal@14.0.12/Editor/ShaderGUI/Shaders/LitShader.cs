using System;
using System.Collections.Generic;
using UnityEngine;

namespace UnityEditor.Rendering.Universal.ShaderGUI
{
    internal class LitShader : BaseShaderGUI
    {
        static readonly string[] workflowModeNames = Enum.GetNames(typeof(LitGUI.WorkflowMode));

        private LitGUI.LitProperties litProperties;
        private LitDetailGUI.LitProperties litDetailProperties;

        public override void FillAdditionalFoldouts(MaterialHeaderScopeList materialScopesList)
        {
            materialScopesList.RegisterHeaderScope(LitDetailGUI.Styles.detailInputs, Expandable.Details, _ => LitDetailGUI.DoDetailArea(litDetailProperties, materialEditor));
        }

        // collect properties from the material properties
        public override void FindProperties(MaterialProperty[] properties)
        {
            base.FindProperties(properties);
            litProperties = new LitGUI.LitProperties(properties);
            litDetailProperties = new LitDetailGUI.LitProperties(properties);
        }

        // material changed check
        public override void ValidateMaterial(Material material)
        {
            SetMaterialKeywords(material, LitGUI.SetMaterialKeywords, LitDetailGUI.SetMaterialKeywords);
        }

        // material main surface options
        public override void DrawSurfaceOptions(Material material)
        {
            // Use default labelWidth
            EditorGUIUtility.labelWidth = 0f;

            if (litProperties.workflowMode != null)
                DoPopup(LitGUI.Styles.workflowModeText, litProperties.workflowMode, workflowModeNames);

            base.DrawSurfaceOptions(material);

            // The transparent screen-space reflection opt-in only applies to transparent materials;
            // opaque materials are already covered by the opaque SSR path.
            bool opaque = surfaceTypeProp == null ||
                          (BaseShaderGUI.SurfaceType)surfaceTypeProp.floatValue == BaseShaderGUI.SurfaceType.Opaque;
            if (!opaque && litProperties.transparentSSRReceive != null)
                DrawFloatToggleProperty(LitGUI.Styles.transparentSSRReceiveText, litProperties.transparentSSRReceive, 1);

            // Refraction is a transparent-only feature. The model defaults to None so existing
            // materials keep their original transparent output until they explicitly opt in.
            if (!opaque && litProperties.refractionModel != null)
            {
                bool beforeRefraction = UnityEngine.Rendering.Universal.UniversalTransparentQueue.IsPreRefraction(material.renderQueue);
                if (beforeRefraction)
                    EditorGUILayout.HelpBox("Before Refraction materials are drawn before the color pyramid; refraction is disabled.", MessageType.Info);
                EditorGUI.BeginDisabledGroup(beforeRefraction);
                DoPopup(LitGUI.Styles.refractionModelText, litProperties.refractionModel, LitGUI.Styles.refractionModelNames);
                bool refracted = litProperties.refractionModel.floatValue > 0.5f;
                EditorGUI.BeginDisabledGroup(!refracted);
                {
                    EditorGUI.indentLevel += 2;
                    if (litProperties.ior != null)
                        materialEditor.ShaderProperty(litProperties.ior, "Index Of Refraction");
                    if (litProperties.thickness != null)
                        materialEditor.ShaderProperty(litProperties.thickness, "Thickness");
                    if (litProperties.transmittanceColor != null)
                        materialEditor.ShaderProperty(litProperties.transmittanceColor, "Transmittance Color");
                    if (litProperties.transmittanceDistance != null)
                        materialEditor.ShaderProperty(litProperties.transmittanceDistance, "Transmittance Absorption Distance");
                    EditorGUI.indentLevel -= 2;
                }
                EditorGUI.EndDisabledGroup();
                EditorGUI.EndDisabledGroup();
            }
        }

        // material main surface inputs
        public override void DrawSurfaceInputs(Material material)
        {
            base.DrawSurfaceInputs(material);
            LitGUI.Inputs(litProperties, materialEditor, material);
            DrawEmissionProperties(material, true);
            DrawTileOffset(materialEditor, baseMapProp);
        }

        // material main advanced options
        public override void DrawAdvancedOptions(Material material)
        {
            if (litProperties.reflections != null && litProperties.highlights != null)
            {
                materialEditor.ShaderProperty(litProperties.highlights, LitGUI.Styles.highlightsText);
                materialEditor.ShaderProperty(litProperties.reflections, LitGUI.Styles.reflectionsText);
            }

            base.DrawAdvancedOptions(material);
        }

        public override void AssignNewShaderToMaterial(Material material, Shader oldShader, Shader newShader)
        {
            if (material == null)
                throw new ArgumentNullException("material");

            // _Emission property is lost after assigning Standard shader to the material
            // thus transfer it before assigning the new shader
            if (material.HasProperty("_Emission"))
            {
                material.SetColor("_EmissionColor", material.GetColor("_Emission"));
            }

            base.AssignNewShaderToMaterial(material, oldShader, newShader);

            if (oldShader == null || !oldShader.name.Contains("Legacy Shaders/"))
            {
                SetupMaterialBlendMode(material);
                return;
            }

            SurfaceType surfaceType = SurfaceType.Opaque;
            BlendMode blendMode = BlendMode.Alpha;
            if (oldShader.name.Contains("/Transparent/Cutout/"))
            {
                surfaceType = SurfaceType.Opaque;
                material.SetFloat("_AlphaClip", 1);
            }
            else if (oldShader.name.Contains("/Transparent/"))
            {
                // NOTE: legacy shaders did not provide physically based transparency
                // therefore Fade mode
                surfaceType = SurfaceType.Transparent;
                blendMode = BlendMode.Alpha;
            }
            material.SetFloat("_Blend", (float)blendMode);

            material.SetFloat("_Surface", (float)surfaceType);
            if (surfaceType == SurfaceType.Opaque)
            {
                material.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            }
            else
            {
                material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            }

            if (oldShader.name.Equals("Standard (Specular setup)"))
            {
                material.SetFloat("_WorkflowMode", (float)LitGUI.WorkflowMode.Specular);
                Texture texture = material.GetTexture("_SpecGlossMap");
                if (texture != null)
                    material.SetTexture("_MetallicSpecGlossMap", texture);
            }
            else
            {
                material.SetFloat("_WorkflowMode", (float)LitGUI.WorkflowMode.Metallic);
                Texture texture = material.GetTexture("_MetallicGlossMap");
                if (texture != null)
                    material.SetTexture("_MetallicSpecGlossMap", texture);
            }
        }
    }
}
