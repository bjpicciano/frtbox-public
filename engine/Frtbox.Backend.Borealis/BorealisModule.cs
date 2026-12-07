using Frtbox.Backend.Core;
using CoreEngine = Frtbox.Backend.Core.Engine;

namespace Frtbox.Backend.Borealis;

internal sealed class BorealisModule : IBackendModule
{
	public void Initialize() => CoreEngine.Starting += _ =>
	{
		global::Borealis.Slang.SlangOutput.Folder ??= global::Borealis.Backend.OfflineShaders.CacheFolderIn( Platform.GameFolder );
		global::Borealis.Slang.SurfaceDeclarations.Warning ??= message => log.Warning( message );

		Frtbox.Backend.Render.Material.ShaderAttributes ??= material =>
			Sandbox.RenderBackend.Default is Sandbox.BorealisVulkanRenderBackend gpu ? gpu.Services?.DeclaredAttributes( material.ShaderName, material.Features ) : null;
		Frtbox.Backend.Render.Material.ShaderVertexSemantics ??= material =>
			Sandbox.RenderBackend.Default is Sandbox.BorealisVulkanRenderBackend gpu ? gpu.Services?.VertexSemantics( material.ShaderName, material.Features ) : null;
	};

	static readonly Sandbox.Diagnostics.Logger log = new( "Shaders" );
}
