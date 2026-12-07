namespace Facepunch;

// Upstream files ours replaces under the same name: the shaders carrying Valve's copyright (judged by their header, never opened) and the asset type table. Deleted so none is on disk while its clean-room replacement is written; a conflict on one keeps ours. A shader upstream no longer marks leaves this list. Self-contained: Sandbox.Test.Unit compiles it in.
internal static class ReplacedUpstreamPaths
{
	public static readonly string[] Paths =
	[
		"game/bin/assettypes.txt",
		"engine/Tests/Borealis.Vulkan.Test/Data/generic.shader",
		"engine/Tests/Borealis.Vulkan.Test/Data/simple.shader",
		"engine/Tests/Borealis.Vulkan.Test/Data/static_overlay.shader",
		"game/core/shaders/passes/frame/copytexture.shader",
		"game/core/shaders/passes/frame/cs_compress_dxt5.shader",
		"game/core/shaders/passes/lighting/cs_volumetric_fog.shader",
		"game/core/shaders/tools/debug/debug_show_texture.shader",
		"game/core/shaders/tools/debug/debug_wireframe_2d.shader",
		"game/core/shaders/tools/debug/debugoverlay_wireframe.shader",
		"game/core/shaders/passes/frame/downsample_depth.shader",
		"game/core/shaders/error.shader",
		"game/core/shaders/eyeball.shader",
		"game/core/shaders/passes/frame/morph_composite.shader",
		"game/core/shaders/sky.shader",
		"game/core/shaders/passes/frame/tonemap_query.shader",
		"game/core/shaders/tools/tools_2d_generic.shader",
		"game/core/shaders/tools/tools_generic.shader",
		"game/core/shaders/tools/tools_light_probe.shader",
		"game/core/shaders/tools/tools_selection_outline.shader",
		"game/core/shaders/tools/tools_selection_overlay.shader",
		"game/core/shaders/tools/tools_selection_stencil_copy.shader",
		"game/core/shaders/tools_shading_complexity.shader",
		"game/core/shaders/tools/tools_solid.shader",
		"game/core/shaders/tools/tools_textured_unlit.shader",
		"game/core/shaders/tools/tools_visualize_collision_mesh.shader",
		"game/core/shaders/ui/ui.shader",
		"game/core/shaders/unlit.shader",
		"game/core/shaders/tools/visualize_quad_overdraw.shader",
	];
}
