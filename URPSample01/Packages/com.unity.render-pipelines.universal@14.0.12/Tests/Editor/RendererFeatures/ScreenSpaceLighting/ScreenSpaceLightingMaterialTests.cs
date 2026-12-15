using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace UnityEditor.Rendering.Universal.Tests
{
    // T9 material coverage: the Core-owned material contract must expose Screen Space Lighting only
    // where the material supplies the data the plugin needs, and clear coat must use its own mask and
    // roughness instead of reusing the base layer smoothness.
    [TestFixture]
    class ScreenSpaceLightingMaterialTests
    {
        static string PackageRoot => Path.Combine(Path.GetDirectoryName(Application.dataPath), "Packages", "com.unity.render-pipelines.universal@14.0.12");

        static string ReadPackageFile(string relativePath)
        {
            string path = Path.Combine(PackageRoot, relativePath);
            Assert.IsTrue(File.Exists(path), $"Expected package file at {path}.");
            return File.ReadAllText(path);
        }

        static void AssertContains(string source, string expected, string label)
        {
            StringAssert.Contains(expected, source, $"{label} is missing '{expected}'.");
        }

        [Test]
        public void LitDeclaresScreenSpaceLightingKeywordsForForwardAndGbuffer()
        {
            string lit = ReadPackageFile("Shaders/Lit.shader");

            int forward = lit.IndexOf("Name \"ForwardLit\"");
            int gbuffer = lit.IndexOf("Name \"GBuffer\"");
            int depthOnly = lit.IndexOf("Name \"DepthOnly\"");
            Assert.Greater(forward, -1);
            Assert.Greater(gbuffer, forward);
            Assert.Greater(depthOnly, gbuffer);

            string forwardBlock = lit.Substring(forward, gbuffer - forward);
            string gbufferBlock = lit.Substring(gbuffer, depthOnly - gbuffer);

            AssertContains(forwardBlock, "_SCREEN_SPACE_GI", "Lit ForwardLit");
            AssertContains(forwardBlock, "_SCREEN_SPACE_GI_PROBE", "Lit ForwardLit");
            AssertContains(forwardBlock, "_SCREEN_SPACE_SSR", "Lit ForwardLit");
            AssertContains(gbufferBlock, "_SCREEN_SPACE_GI", "Lit GBuffer");
            AssertContains(gbufferBlock, "_SCREEN_SPACE_GI_PROBE", "Lit GBuffer");
            AssertContains(gbufferBlock, "_SCREEN_SPACE_SSR", "Lit GBuffer");
        }

        [Test]
        public void ComplexLitGbufferAndTransparentPathsTraceTheCoatRoughness()
        {
            string complexLit = ReadPackageFile("Shaders/ComplexLit.shader");
            int gbuffer = complexLit.IndexOf("Name \"GBuffer\"");
            Assert.Greater(gbuffer, -1, "ComplexLit must keep its GBuffer pass for deferred normal/smoothness data.");
            int depthOnly = complexLit.IndexOf("Name \"DepthOnly\"", gbuffer);
            string gbufferBlock = complexLit.Substring(gbuffer, depthOnly - gbuffer);
            AssertContains(gbufferBlock, "_ _CLEARCOAT _CLEARCOATMAP", "ComplexLit GBuffer clearcoat keywords");

            string litGbuffer = ReadPackageFile("Shaders/LitGBufferPass.hlsl");
            AssertContains(litGbuffer, "#if defined(_CLEARCOAT) || defined(_CLEARCOATMAP)", "Lit GBuffer pass");
            AssertContains(litGbuffer, "CLEAR_COAT_SSR_PERCEPTUAL_ROUGHNESS", "Lit GBuffer pass");
            AssertContains(litGbuffer, "BRDFDataToGbuffer(brdfData, inputData, gbufferSmoothness", "Lit GBuffer pass");
            AssertContains(litGbuffer, "surfaceData.occlusion, true)", "Lit GBuffer pass receiver encoding");

            string pbrGbuffer = ReadPackageFile("Editor/ShaderGraph/Includes/PBRGBufferPass.hlsl");
            AssertContains(pbrGbuffer, "#if defined(_CLEARCOAT)", "ShaderGraph GBuffer pass");
            AssertContains(pbrGbuffer, "CLEAR_COAT_SSR_PERCEPTUAL_ROUGHNESS", "ShaderGraph GBuffer pass");
            AssertContains(pbrGbuffer, "surfaceDescription.Occlusion, true)", "ShaderGraph GBuffer pass receiver encoding");

            string depthNormalsPass = ReadPackageFile("Shaders/LitDepthNormalsPass.hlsl");
            AssertContains(depthNormalsPass, "#if defined(_CLEARCOAT) || defined(_CLEARCOATMAP)", "Lit DepthNormals pass");
            AssertContains(depthNormalsPass, "CLEAR_COAT_SSR_PERCEPTUAL_ROUGHNESS", "Lit DepthNormals pass");
            AssertContains(depthNormalsPass, "SampleClearCoat", "Lit DepthNormals pass");
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ShaderGraphGeneratedPassesKeepComplexLitForwardAndGbufferContract(bool complexLit)
        {
            // Inspect the actual generation descriptors without adding a ShaderGraph assembly
            // reference to the test assembly or creating a temporary shader asset.
            var assembly = typeof(UniversalRenderPipelineAssetEditor).Assembly;
            var targetType = assembly.GetType("UnityEditor.Rendering.Universal.ShaderGraph.UniversalTarget", true);
            var litType = assembly.GetType("UnityEditor.Rendering.Universal.ShaderGraph.UniversalLitSubTarget", true);
            var subShaders = litType.GetNestedType("SubShaders", BindingFlags.NonPublic);
            Assert.IsNotNull(subShaders);
            var generate = subShaders.GetMethod("LitSubShader", BindingFlags.Public | BindingFlags.Static);
            Assert.IsNotNull(generate);
            var target = Activator.CreateInstance(targetType);
            var workflow = Enum.ToObject(generate.GetParameters()[1].ParameterType, 0);
            var descriptor = generate.Invoke(null, new[] { target, workflow, "Opaque", "Geometry", "False", (object)complexLit, true });
            var passes = (IEnumerable)descriptor.GetType().GetField("passes").GetValue(descriptor);
            var lightModes = new List<string>();
            foreach (var item in passes)
            {
                var pass = item.GetType().GetProperty("descriptor").GetValue(item);
                lightModes.Add((string)pass.GetType().GetField("lightMode").GetValue(pass));
            }

            Assert.IsTrue(lightModes.Contains("UniversalGBuffer"));
            CollectionAssert.Contains(lightModes, complexLit ? "UniversalForwardOnly" : "UniversalForward");
            CollectionAssert.Contains(lightModes, complexLit ? "DepthNormalsOnly" : "DepthNormals");
            CollectionAssert.DoesNotContain(lightModes, "ScreenSpaceLightingReceiver");
            CollectionAssert.Contains(lightModes, "UniversalTransparentDepthNormals");
        }

        [TestCase("Shaders/LitDepthNormalsPass.hlsl")]
        [TestCase("Editor/ShaderGraph/Includes/DepthNormalsMaterialPass.hlsl")]
        public void NativeDepthNormalsEncodeMaterialSmoothness(string path)
        {
            string pass = ReadPackageFile(path);
            AssertContains(pass, "EncodeNormalSmoothness", "depth normals material encoding");
            AssertContains(pass, "CLEAR_COAT_SSR_PERCEPTUAL_ROUGHNESS", "depth normals coat roughness");
            if (path == "Shaders/LitDepthNormalsPass.hlsl")
            {
                int displacementIndex = pass.IndexOf("ApplyPerPixelDisplacement(viewDirTS, input.uv)");
                Assert.GreaterOrEqual(displacementIndex, 0);
                if (displacementIndex >= 0)
                {
                    Assert.Greater(pass.IndexOf("SampleMetallicSpecGloss(materialUV, albedoAlpha).a", displacementIndex), displacementIndex);
                    Assert.Greater(pass.IndexOf("SampleNormal(input.uv", displacementIndex), displacementIndex);
                }
            }
        }

        [Test]
        public void SharedDepthNormalsOnlyIncludeStaysMaterialNeutral()
        {
            string pass = ReadPackageFile("Editor/ShaderGraph/Includes/DepthNormalsOnlyPass.hlsl");
            AssertContains(pass, "half4(packedNormalWS, 0.0)", "shared oct normals alpha");
            AssertContains(pass, "half4(NormalizeNormalPerPixel(normalWS), 0.0)", "shared world normals alpha");
            StringAssert.DoesNotContain("encodedSmoothness", pass);
        }

        [TestCase("Shaders/Lit.shader")]
        [TestCase("Shaders/ComplexLit.shader")]
        public void BuiltinLitTransparentSsrReusesDepthNormalsMaterialEvaluation(string path)
        {
            string shader = ReadPackageFile(path);
            int passIndex = shader.IndexOf("Name \"TransparentDepthNormals\"");
            Assert.Greater(passIndex, -1, path + " transparent receiver pass");
            string pass = shader.Substring(passIndex);
            AssertContains(pass, "#pragma vertex DepthNormalsVertex", path + " transparent vertex");
            AssertContains(pass, "#pragma fragment DepthNormalsFragment", path + " transparent fragment");
            AssertContains(pass, "Shaders/LitDepthNormalsPass.hlsl", path + " shared material evaluation");
            AssertContains(pass, "URP_TRANSPARENT_DEPTH_NORMALS", path + " transparent opt-in define");
        }

        [Test]
        public void SharedEncodingCarriesSmoothnessAndReceiverValidity()
        {
            string helper = ReadPackageFile("ShaderLibrary/GBufferSmoothness.hlsl");
            AssertContains(helper, "GBUFFER_SSR_RECEIVER_THRESHOLD 0.5h", "shared encoding");
            AssertContains(helper, "GBUFFER_NON_RECEIVER_SMOOTHNESS_SCALE 0.49h", "shared encoding");
            AssertContains(helper, "half EncodeGBufferSmoothness(half smoothness, bool ssrReceiver)", "shared encoding");
            AssertContains(helper, "half4 EncodeNormalSmoothness(half3 normalData, half smoothness, bool ssrReceiver)", "shared encoding");
            AssertContains(helper, "half DecodeGBufferSmoothness(half encodedSmoothness, out bool ssrReceiver)", "shared encoding");

            string gbuffer = ReadPackageFile("ShaderLibrary/UnityGBuffer.hlsl");
            AssertContains(gbuffer, "#include \"Packages/com.unity.render-pipelines.universal/ShaderLibrary/GBufferSmoothness.hlsl\"", "UnityGBuffer encoding include");
            AssertContains(gbuffer, "EncodeNormalSmoothness(packedNormalWS, surfaceData.smoothness, ssrReceiver)", "SurfaceData GBuffer encoding");
            AssertContains(gbuffer, "EncodeNormalSmoothness(packedNormalWS, smoothness, ssrReceiver)", "BRDF GBuffer encoding");
            AssertContains(gbuffer, "DecodeGBufferSmoothness(gbuffer2.a)", "GBuffer decode");
            StringAssert.Contains("int lightingMode, bool ssrReceiver = false", gbuffer);
            StringAssert.Contains("half occlusion = 1.0, bool ssrReceiver = false", gbuffer);

            // Non-receiver writers keep the default false branch instead of opting into SSR.
            string simpleLit = ReadPackageFile("Shaders/SimpleLitGBufferPass.hlsl");
            StringAssert.Contains("SurfaceDataToGbuffer(surfaceData, inputData, color.rgb, kLightingSimpleLit)", simpleLit);

            string clustered = ReadPackageFile("ShaderLibrary/ClusteredDeferred.hlsl");
            AssertContains(clustered, "GBufferSmoothness.hlsl", "ClusteredDeferred encoding include");
            AssertContains(clustered, "DecodeGBufferSmoothness(gbuffer2.a)", "ClusteredDeferred decode");

            string indirect = ReadPackageFile("Shaders/Utils/ScreenSpaceLighting/SsrIndirectSpecular.compute");
            AssertContains(indirect, "DecodeGBufferSmoothness(gbuffer2.a)", "SsrIndirectSpecular decode");
        }

        [Test]
        public void DecalGbufferSyncHappensBeforeSsrReceiverEncodingAndTrace()
        {
            string litGbuffer = ReadPackageFile("Shaders/LitGBufferPass.hlsl");
            int litDecal = litGbuffer.IndexOf("ApplyDecalToSurfaceData", StringComparison.Ordinal);
            int litEncode = litGbuffer.IndexOf("BRDFDataToGbuffer", StringComparison.Ordinal);
            Assert.GreaterOrEqual(litDecal, 0, "Lit GBuffer must apply DBuffer decals.");
            Assert.Greater(litEncode, litDecal, "Lit GBuffer must encode smoothness/validity after decal modification.");

            string pbrGbuffer = ReadPackageFile("Editor/ShaderGraph/Includes/PBRGBufferPass.hlsl");
            int pbrDecal = pbrGbuffer.IndexOf("ApplyDecal", StringComparison.Ordinal);
            int pbrEncode = pbrGbuffer.IndexOf("BRDFDataToGbuffer", StringComparison.Ordinal);
            Assert.GreaterOrEqual(pbrDecal, 0, "ShaderGraph GBuffer must apply DBuffer decals.");
            Assert.Greater(pbrEncode, pbrDecal, "ShaderGraph GBuffer must encode smoothness/validity after decal modification.");
            AssertContains(pbrGbuffer, "surfaceDescription.Smoothness", "ShaderGraph GBuffer decal smoothness");

            string decalSubTarget = ReadPackageFile("Editor/ShaderGraph/Targets/UniversalDecalSubTarget.cs");
            AssertContains(decalSubTarget, "ColorMask RGB 2", "Decal GBuffer normal target must preserve GBuffer2 alpha.");
            AssertContains(decalSubTarget, "CoreKeywordDescriptors.GBufferNormalsOct", "Decal GBuffer normal must share oct encoding.");

            string decalPass = ReadPackageFile("Runtime/Decal/ScreenSpace/DecalGBufferRenderPass.cs");
            AssertContains(decalPass, "renderPassEvent = RenderPassEvent.AfterRenderingGbuffer;", "Decal GBuffer pass ordering");
            Assert.AreEqual((int)RenderPassEvent.AfterRenderingGbuffer + 2, (int)ScreenSpaceLightingSsrPass.k_RenderPassEvent,
                "SSR runs after the decal GBuffer pass mutates GBuffer2.");
        }

        [Test]
        public void SsrReusesCameraNormalsAndGbufferForEveryRenderer()
        {
            Assert.IsFalse(File.Exists(Path.Combine(PackageRoot,
                "Runtime/RendererFeatures/ScreenSpaceLighting/Passes/SsrReceiverNormalsPass.cs")),
                "The private SslSsrReceiverNormals pass must stay removed.");
            StringAssert.DoesNotContain("SsrReceiverNormalsPass", ReadPackageFile("Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingRendererFeature.cs"));

            string history = ReadPackageFile("Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingHistory.cs");
            StringAssert.DoesNotContain("SslSsrReceiverNormals", history);
            StringAssert.DoesNotContain("ssrReceiverDepth", history);

            string ssr = ReadPackageFile("Runtime/RendererFeatures/ScreenSpaceLighting/Passes/SsrPass.cs");
            StringAssert.DoesNotContain("UsesCameraNormals", ssr);
            StringAssert.DoesNotContain("ssrReceiverNormals", ssr);
            AssertContains(ssr, "ScreenSpaceLightingRenderUtils.GetNormalTexture", "camera normals/GBuffer2 binding");
            AssertContains(ssr, "m_History.readPreviousNormals", "normal history binding");
            AssertContains(ssr, "internal const RenderPassEvent k_RenderPassEvent = (RenderPassEvent)((int)RenderPassEvent.AfterRenderingGbuffer + 2);", "SSR pass ordering");

            string feature = ReadPackageFile("Runtime/RendererFeatures/ScreenSpaceLighting/ScreenSpaceLightingRendererFeature.cs");
            StringAssert.DoesNotContain("ssrUsesCameraNormals", feature);
            StringAssert.DoesNotContain("m_SsrReceiverNormalsPass", feature);
            AssertContains(feature, "ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Normal | ScriptableRenderPassInput.Motion", "SSR input includes Normal for deferred GBuffer");
            AssertContains(feature, "m_ColorHistoryCapturePass.Setup(history, m_Settings.resources, ssgiDispatchActive || ssrActive)", "normal history capture for every SSR renderer");
        }

        [Test]
        public void ClearCoatBlendUsesIndependentMaskAndRoughness()
        {
            string blend = ReadPackageFile("ShaderLibrary/ScreenSpaceLighting/ScreenSpaceLightingBlend.hlsl");

            AssertContains(blend, "ScreenSpaceLightingEvaluateIndirectSpecularClearCoat", "Screen Space Lighting blend");
            AssertContains(blend, "CLEAR_COAT_PERCEPTUAL_ROUGHNESS", "Screen Space Lighting blend");
            AssertContains(blend, "coatMask", "Screen Space Lighting blend");
            AssertContains(blend, "coatEnvironmentSpecular", "Screen Space Lighting blend");
            // The coat lobe must consume the trace with its own weight and the base lobe only through
            // the coat hierarchy blend; a single mixed value applied to both lobes would double count.
            AssertContains(blend, "baseHierarchyWeight", "Screen Space Lighting blend");

            string illumination = ReadPackageFile("ShaderLibrary/GlobalIllumination.hlsl");
            AssertContains(illumination, "ScreenSpaceLightingApplyIndirectSpecularClearCoat", "GlobalIllumination");
        }

        [Test]
        public void ShaderGraphLitWiresScreenSpaceLighting()
        {
            string target = ReadPackageFile("Editor/ShaderGraph/Targets/UniversalTarget.cs");
            AssertContains(target, "referenceName = \"_SCREEN_SPACE_GI\"", "ShaderGraph keyword descriptors");
            AssertContains(target, "referenceName = \"_SCREEN_SPACE_GI_PROBE\"", "ShaderGraph keyword descriptors");
            AssertContains(target, "referenceName = \"_SCREEN_SPACE_SSR\"", "ShaderGraph keyword descriptors");

            string litSubTarget = ReadPackageFile("Editor/ShaderGraph/Targets/UniversalLitSubTarget.cs");
            AssertContains(litSubTarget, "CoreKeywordDescriptors.ScreenSpaceGlobalIllumination", "ShaderGraph Lit keywords");
            AssertContains(litSubTarget, "CoreKeywordDescriptors.ScreenSpaceGlobalIlluminationProbe", "ShaderGraph Lit keywords");
            AssertContains(litSubTarget, "CoreKeywordDescriptors.ScreenSpaceReflections", "ShaderGraph Lit keywords");

            string gbufferPass = ReadPackageFile("Editor/ShaderGraph/Includes/PBRGBufferPass.hlsl");
            AssertContains(gbufferPass, "inputData.normalizedScreenSpaceUV", "ShaderGraph PBRGBufferPass");

            string depthNormalsPass = ReadPackageFile("Editor/ShaderGraph/Includes/DepthNormalsMaterialPass.hlsl");
            AssertContains(depthNormalsPass, "EncodeNormalSmoothness", "ShaderGraph Lit DepthNormals material pass");
            AssertContains(depthNormalsPass, "surfaceDescription.Smoothness", "ShaderGraph Lit DepthNormals material pass");
            AssertContains(litSubTarget, "LitIncludes.DepthNormalsMaterial", "ShaderGraph Lit DepthNormals include");
            AssertContains(litSubTarget, "FragmentDepthNormalsMaterial", "ShaderGraph Lit DepthNormals blocks");

            AssertContains(depthNormalsPass, "surfaceDescription.CoatMask", "ShaderGraph transparent SSR material evaluation");
            AssertContains(depthNormalsPass, "URP_TRANSPARENT_DEPTH_NORMALS", "ShaderGraph transparent prepass");
            AssertContains(litSubTarget, "includes = LitIncludes.DepthNormalsMaterial", "ShaderGraph transparent shared include");
        }

        [Test]
        public void ShaderGraphGbufferRoutesIndirectSpecularToDeferredComposite()
        {
            string gbufferPass = ReadPackageFile("Editor/ShaderGraph/Includes/PBRGBufferPass.hlsl");
            AssertContains(gbufferPass, "if (_GlxSsrAfterGbuffer > 0.5h)", "ShaderGraph PBRGBufferPass");
            AssertContains(gbufferPass, "GlobalIlluminationDeferredDiffuse", "ShaderGraph PBRGBufferPass");
            AssertContains(gbufferPass, "color = GlobalIllumination(brdfData", "ShaderGraph PBRGBufferPass fallback");
        }

        [Test]
        public void UnsupportedMaterialsKeepZeroSmoothnessEncoding()
        {
            string simpleLit = ReadPackageFile("Shaders/SimpleLitDepthNormalsPass.hlsl");
            StringAssert.Contains("half4(packedNormalWS, 0.0)", simpleLit);
            StringAssert.Contains("half4(normalWS, 0.0)", simpleLit);

            string particles = ReadPackageFile("Shaders/Particles/ParticlesDepthNormalsPass.hlsl");
            StringAssert.Contains("half4(NormalizeNormalPerPixel(normalWS), 0.0)", particles);
            StringAssert.Contains("half4(packedNormalWS, 0.0)", particles);

            string terrain = ReadPackageFile("Shaders/Terrain/TerrainLitDepthNormalsPass.hlsl");
            StringAssert.Contains("half4(normalWS, 0.0)", terrain);

            // Unsupported shaders must not declare the Screen Space Lighting keywords either.
            foreach (var path in new[]
                     {
                         "Shaders/SimpleLit.shader",
                         "Shaders/Particles/ParticlesLit.shader",
                         "Shaders/Terrain/TerrainLit.shader",
                     })
            {
                string shader = ReadPackageFile(path);
                StringAssert.DoesNotContain("_SCREEN_SPACE_GI", shader, $"{path} must not consume SSGI.");
                StringAssert.DoesNotContain("_SCREEN_SPACE_SSR", shader, $"{path} must not consume SSR.");
            }
        }

        [Test]
        public void CoatHierarchyKeepsAMissOnTheProbes()
        {
            string blend = ReadPackageFile("ShaderLibrary/ScreenSpaceLighting/ScreenSpaceLightingBlend.hlsl");
            // A miss (weight 0) must leave both lobes untouched: the fallback assignments are the
            // environment reflections, never black or a second probe.
            AssertContains(blend, "baseSpecular = environmentSpecular;", "Screen Space Lighting blend");
            AssertContains(blend, "coatSpecular = coatEnvironmentSpecular;", "Screen Space Lighting blend");
        }

        [Test]
        public void TransparentSsrIsOptInAndUsesItsOwnResult()
        {
            string lit = ReadPackageFile("Shaders/Lit.shader");
            string complexLit = ReadPackageFile("Shaders/ComplexLit.shader");
            foreach (var shader in new[] { lit, complexLit })
            {
                AssertContains(shader, "\"LightMode\" = \"UniversalTransparentDepthNormals\"", "transparent depth normals light mode");
                AssertContains(shader, "_TRANSPARENT_SSR_RECEIVE", "transparent SSR material keyword");
                AssertContains(shader, "_SCREEN_SPACE_TRANSPARENT_SSR", "transparent SSR global keyword");
                AssertContains(shader, "_TransparentSSRReceive", "transparent SSR material property");
            }

            string depthNormalsPass = ReadPackageFile("Shaders/LitDepthNormalsPass.hlsl");
            AssertContains(depthNormalsPass, "URP_TRANSPARENT_DEPTH_NORMALS", "transparent Lit prepass");
            AssertContains(depthNormalsPass, "_TRANSPARENT_SSR_RECEIVE", "transparent Lit opt-in");
            AssertContains(depthNormalsPass, "clip(-1.0)", "transparent Lit opt-in");

            string blend = ReadPackageFile("ShaderLibrary/ScreenSpaceLighting/ScreenSpaceLightingBlend.hlsl");
            AssertContains(blend, "_ScreenSpaceTransparentSsrTexture", "transparent SSR blend input");
            AssertContains(blend, "_ScreenSpaceTransparentSsrParams", "transparent SSR blend input");
            AssertContains(blend, "defined(_TRANSPARENT_SSR_RECEIVE) && defined(_SCREEN_SPACE_TRANSPARENT_SSR)", "transparent SSR blend branch");

            // Materials without the transparent pass can never contribute a ray origin.
            foreach (var path in new[]
                     {
                         "Shaders/SimpleLit.shader",
                         "Shaders/Particles/ParticlesLit.shader",
                         "Shaders/Terrain/TerrainLit.shader",
                     })
            {
                StringAssert.DoesNotContain("UniversalTransparentDepthNormals", ReadPackageFile(path), $"{path} must not be drawn by the transparent prepass.");
                StringAssert.DoesNotContain("_SCREEN_SPACE_TRANSPARENT_SSR", ReadPackageFile(path), $"{path} must not consume transparent SSR.");
            }
        }

        [Test]
        public void LitDeclaresRefractionContractWithSafeDefaults()
        {
            foreach (var shaderPath in new[] { "Shaders/Lit.shader", "Shaders/ComplexLit.shader" })
            {
                string shader = ReadPackageFile(shaderPath);
                AssertContains(shader, "_RefractionModel", shaderPath);
                AssertContains(shader, "[Enum(None, 0, Box, 1, Sphere, 2, Thin, 3)]", shaderPath);
                AssertContains(shader, "_Ior", shaderPath);
                AssertContains(shader, "_Thickness", shaderPath);
                AssertContains(shader, "_TransmittanceColor", shaderPath);
                AssertContains(shader, "_TransmittanceDistance", shaderPath);
                AssertContains(shader, "_REFRACTION_PLANE", shaderPath);
                AssertContains(shader, "_REFRACTION_SPHERE", shaderPath);
                AssertContains(shader, "_REFRACTION_THIN", shaderPath);
                AssertContains(shader, "_SCREEN_SPACE_REFRACTION", shaderPath);

                // The model must default to None so the old transparent output is preserved.
                StringAssert.Contains("_RefractionModel(\"Refraction Model\", Float) = 0.0", shader, $"{shaderPath} must default the refraction model to None.");

                string input = ReadPackageFile("Shaders/LitInput.hlsl");
                AssertContains(input, "float _Ior;", "LitInput refraction uniforms");
                AssertContains(input, "float _TransmittanceDistance;", "LitInput refraction uniforms");
            }
        }

        [Test]
        public void RefractionMaterialPathFallsBackWithoutInputs()
        {
            string refraction = ReadPackageFile("ShaderLibrary/ScreenSpaceLighting/ScreenSpaceRefraction.hlsl");
            // Missing keyword, zero intensity and an unavailable pyramid keep the legacy output; a
            // missing proxy only disables the screen trace and leaves the probe fallback active.
            AssertContains(refraction, "if (proxyMode == SSL_REFRACTION_PROXY_MODE_NONE)", "refraction proxy guard");
            AssertContains(refraction, "if (pyramidMipCount <= 0 || intensity <= 0.0)", "refraction pyramid guard");
            AssertContains(refraction, "ScreenSpaceRefractionEdgeFade", "refraction edge fade");
            AssertContains(refraction, "ScreenSpaceRefractionToAbsorption", "refraction transmittance");
            AssertContains(refraction, "RefractionModelSphere", "refraction sphere model");
            AssertContains(refraction, "RefractionModelBox", "refraction box model");
            AssertContains(refraction, "LinearEyeDepth(hitDeviceDepth, _ZBufferParams)", "refraction depth rejection");
            AssertContains(refraction, "_SslRefractionColorPyramid", "refraction color pyramid input");
            AssertContains(refraction, "(1.0h - input.specularFGD)", "refraction fresnel transmission");
            AssertContains(refraction, "SSL_REFRACTION_PROXY_MODE_INFINITE", "infinite proxy fallback");

            // P0-1: the screen miss continues with the reflection probe/sky for the remaining weight.
            AssertContains(refraction, "half3 ScreenSpaceRefractionTransmission", "refraction probe fallback");
            AssertContains(refraction, "saturate(1.0h - result.weight)", "refraction remaining weight");
            AssertContains(refraction, "GlossyEnvironmentReflection", "refraction probe fallback sampling");

            // P1-2: the Thin model uses the same 0.005 distance for absorption and thickness.
            AssertContains(refraction, "float absorptionDistance = 0.005;", "Thin absorption distance");

            string forward = ReadPackageFile("Shaders/LitForwardPass.hlsl");
            AssertContains(forward, "ScreenSpaceRefractionEvaluate", "Lit forward pass refraction");
            AssertContains(forward, "ScreenSpaceRefractionTransmission", "Lit forward pass probe fallback");
            // P0-2: HDRP's transmittance mask and opaque refractive surface.
            AssertContains(forward, "UniversalFragmentPBRSplit", "Lit forward pass lighting split");
            AssertContains(forward, "saturate(1.0h - surfaceData.alpha)", "Lit forward pass transmittance mask");
            AssertContains(forward, "color.a = refraction.valid ? 1.0h : surfaceData.alpha;", "Lit forward pass refraction alpha");
        }

        [Test]
        public void ShaderGraphLitWiresRefractionAndTransparentPrepass()
        {
            string target = ReadPackageFile("Editor/ShaderGraph/Targets/UniversalTarget.cs");
            AssertContains(target, "referenceName = \"_SCREEN_SPACE_REFRACTION\"", "ShaderGraph refraction keyword");

            string litSubTarget = ReadPackageFile("Editor/ShaderGraph/Targets/UniversalLitSubTarget.cs");
            AssertContains(litSubTarget, "CoreKeywordDescriptors.ScreenSpaceRefraction", "ShaderGraph Lit keywords");
            AssertContains(litSubTarget, "LitDefines.RefractionPlane", "ShaderGraph Lit refraction keywords");
            AssertContains(litSubTarget, "LitDefines.TransparentSSRReceive", "ShaderGraph Lit transparent SSR keyword");
            AssertContains(litSubTarget, "lightMode = \"UniversalTransparentDepthNormals\"", "ShaderGraph transparent prepass");
            AssertContains(litSubTarget, "URP_TRANSPARENT_DEPTH_NORMALS", "ShaderGraph transparent prepass define");
            AssertContains(litSubTarget, "Property.RefractionModel", "ShaderGraph refraction properties");
            AssertContains(litSubTarget, "Property.TransmittanceColor", "ShaderGraph refraction properties");

            string depthNormals = ReadPackageFile("Editor/ShaderGraph/Includes/DepthNormalsMaterialPass.hlsl");
            AssertContains(depthNormals, "defined(URP_TRANSPARENT_DEPTH_NORMALS)", "ShaderGraph transparent shared include");
            AssertContains(depthNormals, "_TRANSPARENT_SSR_RECEIVE", "ShaderGraph transparent receiver opt-in");
            AssertContains(depthNormals, "clip(-1.0)", "ShaderGraph transparent receiver opt-in");

            string forward = ReadPackageFile("Editor/ShaderGraph/Includes/PBRForwardPass.hlsl");
            AssertContains(forward, "ScreenSpaceRefractionEvaluate", "ShaderGraph forward refraction");
            AssertContains(forward, "ScreenSpaceRefractionTransmission", "ShaderGraph forward probe fallback");
            AssertContains(forward, "UniversalFragmentPBRSplit", "ShaderGraph forward lighting split");
            AssertContains(forward, "saturate(1.0h - surface.alpha)", "ShaderGraph forward transmittance mask");
        }
    }
}