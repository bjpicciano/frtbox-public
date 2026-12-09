namespace Frtbox.Import.Textures;

// Their source images are not in the repo, so each is made from what it is, by the shaders that read it.
// The BRDF table stores square roots, as the shader squares what it samples.
// No shader samples ltc_mat and ltc_amp yet, so they are the identity transform and unit amplitude.
public static class LookupTextures
{
	// Raise with any change to what the textures hold, so the import cache's copies are made again.
	public const string Version = "1";

	public static bool Makes( string resourcePath ) => Normalize( resourcePath ) is "textures/dev/ggx_integrate_brdf_lut_schlick.vtex" or "textures/dev/blue_noise_256.vtex" or "textures/dev/ltc_mat.vtex" or "textures/dev/ltc_amp.vtex";

	static string Normalize( string resourcePath ) => resourcePath.Replace( '\\', '/' ).TrimStart( '/' ).ToLowerInvariant();

	public static TextureData? Generate( string resourcePath ) => Normalize( resourcePath ) switch
	{
		"textures/dev/ggx_integrate_brdf_lut_schlick.vtex" => brdf.Value,
		"textures/dev/blue_noise_256.vtex" => blueNoise.Value,
		"textures/dev/ltc_mat.vtex" => Floats( 64, 1, 0, 0, 1 ),
		"textures/dev/ltc_amp.vtex" => Floats( 64, 1, 0, 0, 0 ),
		_ => null,
	};

	static readonly Lazy<TextureData> brdf = new( () => BrdfLookup( 256, 256 ) );
	static readonly Lazy<TextureData> blueNoise = new( () => BlueNoise( 256 ) );

	public static TextureData BrdfLookup( int size, int samples )
	{
		var data = new byte[size * size * 4];
		Parallel.For( 0, size, y =>
		{
			var roughness = (y + 0.5) / size;
			for ( int x = 0; x < size; x++ )
			{
				var (scale, bias) = SplitSum( Math.Max( (x + 0.5) / size, 1e-4 ), roughness, samples );
				var at = (y * size + x) * 4;
				data[at] = Unorm( Math.Sqrt( scale ) );
				data[at + 1] = Unorm( Math.Sqrt( bias ) );
				data[at + 3] = 255;
			}
		} );

		return Made( size, TextureFormat.Rgba8, data );
	}

	public static (double Scale, double Bias) SplitSum( double nDotV, double roughness, int samples )
	{
		var alpha = roughness * roughness;
		var k = alpha / 2;
		double vx = Math.Sqrt( 1 - nDotV * nDotV ), vz = nDotV;
		double scale = 0, bias = 0;
		for ( int i = 0; i < samples; i++ )
		{
			var u = (i + 0.5) / samples;
			var v = RadicalInverse( (uint)i );
			var phi = 2 * Math.PI * v;
			var cosTheta = Math.Sqrt( (1 - u) / (1 + (alpha * alpha - 1) * u) );
			var sinTheta = Math.Sqrt( 1 - cosTheta * cosTheta );
			double hx = sinTheta * Math.Cos( phi ), hy = sinTheta * Math.Sin( phi ), hz = cosTheta;

			var vDotH = vx * hx + vz * hz;
			var lz = 2 * vDotH * hz - vz;
			if ( lz <= 0 ) continue;

			var g = nDotV / (nDotV * (1 - k) + k) * (lz / (lz * (1 - k) + k));
			var visibility = g * vDotH / (hz * nDotV);
			var fresnel = Math.Pow( 1 - vDotH, 5 );
			scale += (1 - fresnel) * visibility;
			bias += fresnel * visibility;
		}

		return (scale / samples, bias / samples);
	}

	static double RadicalInverse( uint bits )
	{
		bits = (bits << 16) | (bits >> 16);
		bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
		bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
		bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
		bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
		return bits * 2.3283064365386963e-10;
	}

	public static TextureData BlueNoise( int size )
	{
		var data = new byte[size * size * 4];
		for ( int channel = 0; channel < 4; channel++ )
		{
			var values = BlueNoiseChannel( size, 0x5EED0 + channel );
			for ( int i = 0; i < values.Length; i++ ) data[i * 4 + channel] = (byte)Math.Min( 255, (int)(values[i] * 256) );
		}

		return Made( size, TextureFormat.Rgba8, data );
	}

	public static double[] BlueNoiseChannel( int size, int seed )
	{
		var random = new Random( seed );
		var values = new double[size * size];
		for ( int i = 0; i < values.Length; i++ ) values[i] = random.NextDouble();

		const double sigma = 1.0;
		const int radius = 4;
		var kernel = new double[radius * 2 + 1];
		for ( int i = -radius; i <= radius; i++ ) kernel[i + radius] = Math.Exp( -i * i / (2 * sigma * sigma) );
		var sum = kernel.Sum();
		for ( int i = 0; i < kernel.Length; i++ ) kernel[i] /= sum;

		var row = new double[values.Length];
		var blur = new double[values.Length];
		for ( int pass = 0; pass < 12; pass++ )
		{
			for ( int y = 0; y < size; y++ )
				for ( int x = 0; x < size; x++ )
				{
					double s = 0;
					for ( int i = -radius; i <= radius; i++ ) s += kernel[i + radius] * values[y * size + (x + i + size) % size];
					row[y * size + x] = s;
				}

			for ( int y = 0; y < size; y++ )
				for ( int x = 0; x < size; x++ )
				{
					double s = 0;
					for ( int i = -radius; i <= radius; i++ ) s += kernel[i + radius] * row[(y + i + size) % size * size + x];
					blur[y * size + x] = s;
				}

			for ( int i = 0; i < values.Length; i++ ) values[i] -= blur[i];

			var order = Enumerable.Range( 0, values.Length ).OrderBy( i => values[i] ).ToArray();
			for ( int rank = 0; rank < order.Length; rank++ ) values[order[rank]] = (double)rank / order.Length;
		}

		return values;
	}

	static TextureData Floats( int size, float r, float g, float b, float a )
	{
		var data = new byte[size * size * 16];
		var texel = new[] { r, g, b, a };
		for ( int i = 0; i < size * size; i++ ) Buffer.BlockCopy( texel, 0, data, i * 16, 16 );
		return Made( size, TextureFormat.Rgba32Float, data );
	}

	static TextureData Made( int size, TextureFormat format, byte[] data ) => new()
	{
		Width = size,
		Height = size,
		Format = format,
		Kind = TextureKind.Linear,
		Layers = [data],
	};

	static byte Unorm( double value ) => (byte)Math.Clamp( (int)Math.Round( value * 255 ), 0, 255 );
}
