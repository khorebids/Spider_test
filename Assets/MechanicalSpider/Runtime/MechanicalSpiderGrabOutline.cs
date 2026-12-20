using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

public sealed class MechanicalSpiderGrabOutline : ScriptableRendererFeature
{
    [SerializeField] private Material material;

    private OutlinePass outline;

    public override void Create()
    {
        outline = new OutlinePass { renderPassEvent = RenderPassEvent.BeforeRenderingTransparents };
        outline.ConfigureInput(ScriptableRenderPassInput.Depth);
    }

    public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
    {
        MechanicalSpiderGrabber source = MechanicalSpiderGrabber.HighlightSource;
        if (material == null || source == null || source.HighlightCamera != renderingData.cameraData.camera ||
            source.HighlightParts.Count == 0)
            return;

        outline.Setup(material, source.HighlightParts);
        renderer.EnqueuePass(outline);
    }

    private sealed class OutlinePass : ScriptableRenderPass
    {
        private Material material;
        private IReadOnlyList<(Renderer renderer, int submeshes)> parts;

        private sealed class MaskData
        {
            public Material material;
            public IReadOnlyList<(Renderer renderer, int submeshes)> parts;
        }

        private sealed class OutlineData
        {
            public Material material;
            public TextureHandle mask;
        }

        public void Setup(Material outlineMaterial, IReadOnlyList<(Renderer renderer, int submeshes)> outlineParts)
        {
            material = outlineMaterial;
            parts = outlineParts;
        }

        public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
        {
            var resources = frameData.Get<UniversalResourceData>();
            if (!resources.cameraDepthTexture.IsValid())
                return;

            TextureDesc descriptor = resources.activeColorTexture.GetDescriptor(graph);
            descriptor.name = "Spider Grab Mask";
            descriptor.colorFormat = GraphicsFormat.R8_UNorm;
            descriptor.depthBufferBits = DepthBits.None;
            descriptor.msaaSamples = MSAASamples.None;
            descriptor.bindTextureMS = false;
            descriptor.filterMode = FilterMode.Point;
            descriptor.wrapMode = TextureWrapMode.Clamp;
            descriptor.clearBuffer = true;
            descriptor.clearColor = Color.clear;
            TextureHandle mask = graph.CreateTexture(descriptor);

            using (var builder = graph.AddRasterRenderPass<MaskData>("Spider Grab Mask", out var data))
            {
                data.material = material;
                data.parts = parts;
                builder.UseTexture(resources.cameraDepthTexture, AccessFlags.Read);
                builder.SetRenderAttachment(mask, 0, AccessFlags.Write);
                builder.SetRenderFunc(static (MaskData pass, RasterGraphContext context) =>
                {
                    foreach (var part in pass.parts)
                    {
                        if (part.renderer == null || !part.renderer.enabled || part.renderer.forceRenderingOff ||
                            !part.renderer.gameObject.activeInHierarchy)
                            continue;

                        for (int i = 0; i < part.submeshes; i++)
                            context.cmd.DrawRenderer(part.renderer, pass.material, i, 0);
                    }
                });
            }

            using (var builder = graph.AddRasterRenderPass<OutlineData>("Spider Grab Outline", out var data))
            {
                data.material = material;
                data.mask = mask;
                builder.UseTexture(mask, AccessFlags.Read);
                builder.SetRenderAttachment(resources.activeColorTexture, 0, AccessFlags.ReadWrite);
                builder.SetRenderFunc(static (OutlineData pass, RasterGraphContext context) =>
                    Blitter.BlitTexture(context.cmd, pass.mask, new Vector4(1f, 1f, 0f, 0f), pass.material, 1));
            }
        }
    }
}
