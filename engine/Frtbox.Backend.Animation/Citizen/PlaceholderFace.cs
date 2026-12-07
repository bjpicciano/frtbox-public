using System;
using System.Collections.Generic;
using System.Linq;
using Frtbox.Import.Meshes;
using N = System.Numerics;

namespace Frtbox.Backend.Animation;

// Morphs named as the ARKit face blend shapes, the public list face rigs and games name theirs by
internal static class PlaceholderFace
{
	public static readonly string[] Morphs = ["jawOpen", "mouthSmile_L", "mouthSmile_R", "mouthFrown_L", "mouthFrown_R", "eyeBlink_L", "eyeBlink_R", "browInnerUp"];

	// Relative to the head bone at the coded size; all above the chest's shell, which hides the head's lower part
	static readonly Dictionary<string, (N.Vector3 At, float Reach, N.Vector3 Move)> shapes = new()
	{
		["jawOpen"] = (new( 4.3f, 0, 3 ), 2.8f, new( 1.4f, 0, -1.0f )),
		["mouthSmile_L"] = (new( 4.1f, 1.6f, 3.6f ), 1.6f, new( -0.3f, 0.5f, 0.6f )),
		["mouthSmile_R"] = (new( 4.1f, -1.6f, 3.6f ), 1.6f, new( -0.3f, -0.5f, 0.6f )),
		["mouthFrown_L"] = (new( 4.1f, 1.6f, 3.6f ), 1.6f, new( 0, 0.2f, -0.6f )),
		["mouthFrown_R"] = (new( 4.1f, -1.6f, 3.6f ), 1.6f, new( 0, -0.2f, -0.6f )),
		["eyeBlink_L"] = (new( 3.8f, 1.5f, 5.6f ), 1.2f, new( -0.6f, 0, -0.2f )),
		["eyeBlink_R"] = (new( 3.8f, -1.5f, 5.6f ), 1.2f, new( -0.6f, 0, -0.2f )),
		["browInnerUp"] = (new( 3.6f, 0, 7 ), 1.6f, new( 0.1f, 0, 0.6f )),
	};

	public static List<MeshMorph> Make( MeshSurface surface, int first, int end, N.Vector3 head, float scale )
	{
		var morphs = new List<MeshMorph>();
		foreach ( var name in Morphs )
		{
			var (at, reach, move) = shapes[name];
			var point = head + at * scale;
			var vertices = new List<int>();
			var offsets = new List<N.Vector3>();
			for ( var v = first; v < end; v++ )
			{
				var falloff = 1 - N.Vector3.Distance( surface.Positions[v], point ) / (reach * scale);
				if ( falloff <= 0 ) continue;
				vertices.Add( v );
				offsets.Add( move * scale * (falloff * falloff * (3 - 2 * falloff)) );
			}

			morphs.Add( MorphNormals.Derive( surface, new MeshMorph { Name = name, Vertices = [.. vertices], Positions = [.. offsets], Normals = new N.Vector3[vertices.Count] } ) );
		}

		return morphs;
	}
}
