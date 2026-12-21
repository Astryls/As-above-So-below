using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Brutal.VulkanApi;
using Brutal.VulkanApi.Abstractions;
using Waylith.Rendering;

namespace AsAboveSoBelow
{
    public static partial class ABStackedWaylith
    {
        // These points are private. Registering them would change the viewed map's textures.
        [UnsafeAccessor(UnsafeAccessorKind.Constructor)]
        private static extern SceneGrabPoint PrivatePoint(string name, int queue);

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "overrideResources")]
        private static extern ref MaterialTextureResourceSet<Texture> Overrides(FinalDrawItem draw);

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "overrideUniforms")]
        private static extern ref MaterialUniformBytes Uniforms(FinalDrawItem draw);

        [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "hasOverride")]
        private static extern ref bool HasOverride(FinalDrawItem draw);

        private static readonly int WaterOutputId = ShaderPropertyId.GetOrCreate("_WaterOutputTex");

        private static bool ReadsWater(FinalDrawItem draw)
        {
            foreach (var field in draw.Binding.Shader.MaterialLayout.TextureSlots)
                if (field.PropertyId == WaterOutputId)
                    return true;
            return false;
        }

        private static void BindTexture(FinalDrawItem draw, int propertyId, Texture texture)
        {
            // Preserve property blocks and any other texture override on this frame's item.
            var textures = draw.Resources;
            foreach (var field in draw.Binding.Shader.MaterialLayout.TextureSlots)
                if (field.PropertyId == propertyId)
                    textures.Set(field.ResourceSlot, texture);
            Uniforms(draw) = draw.Uniforms;
            Overrides(draw) = textures;
            HasOverride(draw) = true;
        }

        // The render thread submits all floor copies and fragment readers to one graphics queue.
        // RecordGrab barriers order the next overwrite after previous fragment reads.
        private sealed class FloorScene : IDisposable
        {
            private readonly DeviceEx device;
            private readonly SceneGrabTargets targets;
            // A busy format/extent group retains all the points it has encountered until it retires.
            private readonly Dictionary<SceneGrabPoint, SceneGrabPoint> points = new();
            private readonly List<GpuTextureAllocation> placeholders = new();
            public readonly VkRenderPass first, resume;
            public int users; // One reference per enrolled floor until its payload releases the floor.
            public int lastCapture;

            public FloorScene(DeviceEx device, VkFormat format, int width, int height)
            {
                this.device = device;
                targets = new SceneGrabTargets(format);
                targets.SetExtent(width, height);
                first = CreatePass(format, VkAttachmentLoadOp.Clear);
                try { resume = CreatePass(format, VkAttachmentLoadOp.Load); }
                catch
                {
                    device.DestroyRenderPass(first, device.VkAllocator);
                    throw;
                }
            }

            public void Dispose()
            {
                targets.Dispose();
                foreach (var point in points.Values) point.Texture.Dispose();
                foreach (var allocation in placeholders) allocation?.Dispose();
                device.DestroyRenderPass(resume, device.VkAllocator);
                device.DestroyRenderPass(first, device.VkAllocator);
            }

            public void Bind(FloorPass floor)
            {
                foreach (FinalDrawItem draw in floor.readers)
                {
                    SceneGrabPoint source = draw.Binding.Shader.SceneGrab;
                    if (!points.TryGetValue(source, out var point))
                    {
                        point = PrivatePoint(source.Name, source.Queue);
                        // RecordGrab replaces the constructor's 1x1 allocation without
                        // releasing it. Retire it with the shared scene.
                        placeholders.Add(point.Texture.GpuResource);
                        point.Texture.GpuResource = null;
                        points.Add(source, point);
                    }

                    BindTexture(draw, source.TexturePropertyId, point.Texture);
                }
                floor.grabs.Sort((a, b) => a.Queue.CompareTo(b.Queue));
            }

            public void Grab(CommandBuffer cb, SceneGrabPoint source, VkImage image)
            {
                targets.RecordGrab(cb, points[source], image);
            }

            // Keep the baker's attachment formats, subpass and external dependencies
            // compatible with its framebuffer and cached pipelines. Store depth and stencil
            // across copies, then load all three attachments on the next slice.
            private unsafe VkRenderPass CreatePass(VkFormat format, VkAttachmentLoadOp op)
            {
                VkAttachmentDescription* attachments = stackalloc VkAttachmentDescription[2];
                attachments[0] = new VkAttachmentDescription
                {
                    Format = format, Samples = VkSampleCountFlags._1Bit,
                    LoadOp = op, StoreOp = VkAttachmentStoreOp.Store,
                    StencilLoadOp = VkAttachmentLoadOp.DontCare, StencilStoreOp = VkAttachmentStoreOp.DontCare,
                    InitialLayout = VkImageLayout.ShaderReadOnlyOptimal, FinalLayout = VkImageLayout.ShaderReadOnlyOptimal,
                };
                attachments[1] = new VkAttachmentDescription
                {
                    Format = VkFormat.D32SFloatS8UInt, Samples = VkSampleCountFlags._1Bit,
                    LoadOp = op, StoreOp = VkAttachmentStoreOp.Store,
                    StencilLoadOp = op, StencilStoreOp = VkAttachmentStoreOp.Store,
                    InitialLayout = op == VkAttachmentLoadOp.Clear ? VkImageLayout.Undefined : VkImageLayout.DepthStencilAttachmentOptimal,
                    FinalLayout = VkImageLayout.DepthStencilAttachmentOptimal,
                };
                var color = new VkAttachmentReference { Attachment = 0, Layout = VkImageLayout.ColorAttachmentOptimal };
                var depth = new VkAttachmentReference { Attachment = 1, Layout = VkImageLayout.DepthStencilAttachmentOptimal };
                var subpass = new VkSubpassDescription
                {
                    PipelineBindPoint = VkPipelineBindPoint.Graphics, ColorAttachmentCount = 1,
                    ColorAttachments = &color, DepthStencilAttachment = &depth,
                };
                const VkPipelineStageFlags stages = VkPipelineStageFlags.EarlyFragmentTestsBit |
                    VkPipelineStageFlags.LateFragmentTestsBit | VkPipelineStageFlags.ColorAttachmentOutputBit;
                const VkAccessFlags access = VkAccessFlags.ColorAttachmentReadBit | VkAccessFlags.ColorAttachmentWriteBit |
                    VkAccessFlags.DepthStencilAttachmentReadBit | VkAccessFlags.DepthStencilAttachmentWriteBit;
                VkSubpassDependency* deps = stackalloc VkSubpassDependency[2];
                deps[0] = new VkSubpassDependency
                {
                    SrcSubpass = -1, DstSubpass = 0, SrcStageMask = VkPipelineStageFlags.FragmentShaderBit,
                    DstStageMask = stages, SrcAccessMask = VkAccessFlags.ShaderReadBit, DstAccessMask = access,
                };
                deps[1] = new VkSubpassDependency
                {
                    SrcSubpass = 0, DstSubpass = -1, SrcStageMask = stages,
                    DstStageMask = VkPipelineStageFlags.FragmentShaderBit, SrcAccessMask = access, DstAccessMask = VkAccessFlags.ShaderReadBit,
                };
                return device.CreateRenderPass(new VkRenderPassCreateInfo
                {
                    AttachmentCount = 2, Attachments = attachments, SubpassCount = 1, Subpasses = &subpass,
                    DependencyCount = 2, Dependencies = deps,
                }, device.VkAllocator);
            }
        }
    }
}
