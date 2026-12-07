using Borealis.Vulkan;

namespace Borealis.Backend;

public sealed partial class BackendDevice
{
	// A view's first clear covers only the ranges its frame uses and later clears only the words it marked, so a mask must start
	// at zero; a new one can be memory the allocator kept from another buffer, still holding that buffer's bits
	readonly HashSet<BufferHandle> unzeroedMasks = new();

	BufferHandle Unzeroed( BufferHandle mask )
	{
		lock ( unzeroedMasks )
		{
			unzeroedMasks.RemoveWhere( made => !Gpu.IsAlive( made ) );
			unzeroedMasks.Add( mask );
		}

		return mask;
	}

	internal void ZeroNewMask( CommandList list, BufferHandle mask )
	{
		lock ( unzeroedMasks )
		{
			if ( !unzeroedMasks.Remove( mask ) ) return;
		}

		list.FillBuffer( mask, 0 );
		list.Barrier( PipelineStage.Transfer, MemoryAccess.TransferWrite, PipelineStage.Transfer | PipelineStage.ComputeShader, MemoryAccess.TransferWrite | MemoryAccess.ShaderRead | MemoryAccess.ShaderWrite );
	}
}
