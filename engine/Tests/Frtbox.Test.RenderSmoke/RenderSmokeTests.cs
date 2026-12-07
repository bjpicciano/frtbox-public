using System.Numerics;
using Borealis.Vulkan;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: DoNotParallelize]

namespace Frtbox.Test.RenderSmoke;

// Lavapipe alone, so the test is the same on every machine and never touches a GPU: python engine/Tools/NativeDeps/nativedeps.py fetch lavapipe
[TestClass]
public class RenderSmokeTests
{
	static string? icd;

	[ClassInitialize]
	public static void PointTheLoaderAtLavapipe( TestContext context )
	{
		icd = FindLavapipe();
		if ( icd is null ) return;
		// This process only: the loader reads them when the first instance is made
		Environment.SetEnvironmentVariable( "VK_DRIVER_FILES", icd );
		Environment.SetEnvironmentVariable( "VK_ICD_FILENAMES", icd );
	}

	[TestMethod]
	public void LavapipeRendersAFrameThatReadsBack()
	{
		if ( icd is null ) Assert.Inconclusive( "Lavapipe isn't fetched: python engine/Tools/NativeDeps/nativedeps.py fetch lavapipe" );
		if ( !Device.IsSupported ) Assert.Inconclusive( "no Vulkan loader on this machine" );

		using var device = Device.Create( new DeviceOptions { ApplicationName = "frtbox render smoke", Presentation = false } );
		Assert.IsTrue( device.Adapter.Software, $"rendered on {device.Adapter.Name}, not Lavapipe" );
		StringAssert.Contains( device.Adapter.Name, "llvmpipe" );
		Console.WriteLine( $"render smoke: {device.Adapter.Name}" );

		const int Size = 64;
		var clear = new Vector4( 0.25f, 0.5f, 0.75f, 1 );
		var target = device.CreateTexture( TextureInfo.RenderTarget( Size, Size, Format.RGBA8Unorm, name: "Smoke target" ) );
		var readback = device.CreateBuffer( new BufferInfo { Size = Size * Size * 4, Memory = MemoryLocation.Readback, Name = "Smoke readback" } );
		try
		{
			device.Map( readback ).Fill( 0xCD );
			var list = device.BeginCommandList( name: "Smoke frame" );
			list.BeginRendering( [new ColorTarget { Texture = target, Load = LoadOp.Clear, Store = StoreOp.Store, ClearColor = clear }] );
			list.EndRendering();
			list.CopyTextureToBuffer( target, 0, 0, readback );
			device.Wait( device.Submit( list ) );

			var pixels = device.Map( readback ).ToArray();
			byte[] expected = [64, 128, 191, 255];
			for ( int i = 0; i < pixels.Length; i += 4 )
			{
				for ( int c = 0; c < 4; c++ )
				{
					if ( Math.Abs( pixels[i + c] - expected[c] ) > 1 )
						Assert.Fail( $"pixel {i / 4} is ({pixels[i]}, {pixels[i + 1]}, {pixels[i + 2]}, {pixels[i + 3]}), cleared to ({string.Join( ", ", expected )})" );
				}
			}
		}
		finally
		{
			device.WaitIdle();
			device.Destroy( target );
			device.Destroy( readback );
		}
	}

	static string? FindLavapipe()
	{
		var root = Environment.GetEnvironmentVariable( "FRTBOX_DEPS" );
		if ( string.IsNullOrEmpty( root ) )
			root = OperatingSystem.IsWindows()
				? Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.LocalApplicationData ), "frtbox", "deps" )
				: Path.Combine( Environment.GetEnvironmentVariable( "XDG_CACHE_HOME" ) ?? Path.Combine( Environment.GetFolderPath( Environment.SpecialFolder.UserProfile ), ".cache" ), "frtbox", "deps" );
		var native = Path.Combine( root, "native" );
		if ( Directory.Exists( native ) )
		{
			var fetched = Directory.GetDirectories( native, "lavapipe-*" )
				.Where( x => File.Exists( Path.Combine( x, ".frtbox-dep.json" ) ) && File.Exists( Path.Combine( x, "x64", "lvp_icd.x86_64.json" ) ) )
				.OrderByDescending( Directory.GetLastWriteTimeUtc ).FirstOrDefault();
			if ( fetched is not null ) return Path.Combine( fetched, "x64", "lvp_icd.x86_64.json" );
		}

		const string system = "/usr/share/vulkan/icd.d/lvp_icd.x86_64.json";
		return !OperatingSystem.IsWindows() && File.Exists( system ) ? system : null;
	}
}
