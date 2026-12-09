using System.Numerics;
using NVector3 = System.Numerics.Vector3;

namespace Frtbox.Backend.Physics;

// Computed here rather than by Box3D so a body reports its mass the moment a shape is added
internal struct MassProperties
{
	public float Mass;
	public NVector3 Center;

	public Matrix4x4 Inertia;

	public static MassProperties Sphere( Vector3 center, float radius, float density )
	{
		var mass = density * Units.CubicMetresPerCubicInch * (4f / 3f) * MathF.PI * radius * radius * radius;
		var i = 0.4f * mass * radius * radius;
		return new MassProperties { Mass = mass, Center = center._vec, Inertia = Diagonal( i, i, i ) };
	}

	public static MassProperties Box( Vector3 center, Rotation rotation, Vector3 extents, float density )
	{
		var e = extents.Abs();
		var mass = density * Units.CubicMetresPerCubicInch * 8f * e.x * e.y * e.z;
		var local = Diagonal( mass / 3f * (e.y * e.y + e.z * e.z), mass / 3f * (e.x * e.x + e.z * e.z), mass / 3f * (e.x * e.x + e.y * e.y) );
		return new MassProperties { Mass = mass, Center = center._vec, Inertia = Rotate( local, rotation ) };
	}

	public static MassProperties Capsule( Vector3 a, Vector3 b, float radius, float density )
	{
		var axis = b - a;
		var h = axis.Length;
		var r = radius;
		var rho = density * Units.CubicMetresPerCubicInch;
		var cylinder = rho * MathF.PI * r * r * h;
		var hemisphere = rho * (2f / 3f) * MathF.PI * r * r * r;
		var mass = cylinder + 2 * hemisphere;

		var along = cylinder * r * r / 2f + 2 * hemisphere * 0.4f * r * r;
		var across = cylinder * (r * r / 4f + h * h / 12f) + 2 * hemisphere * (0.4f * r * r + h * h / 4f + 3f * h * r / 8f);

		var local = Diagonal( across, across, along );
		var rotation = h > 1e-6f ? global::Rotation.FromToRotation( Vector3.Up, axis / h ) : global::Rotation.Identity;
		return new MassProperties { Mass = mass, Center = ((a + b) * 0.5f)._vec, Inertia = Rotate( local, rotation ) };
	}

	public static MassProperties Mesh( ReadOnlySpan<Vector3> vertices, ReadOnlySpan<int> triangles, in Transform local, float density )
	{
		double volume = 0;
		double cx = 0, cy = 0, cz = 0;
		double xx = 0, yy = 0, zz = 0, xy = 0, yz = 0, zx = 0;

		for ( int t = 0; t + 2 < triangles.Length; t += 3 )
		{
			var p0 = local.PointToWorld( vertices[triangles[t]] );
			var p1 = local.PointToWorld( vertices[triangles[t + 1]] );
			var p2 = local.PointToWorld( vertices[triangles[t + 2]] );

			double ax = p0.x, ay = p0.y, az = p0.z;
			double bx = p1.x, by = p1.y, bz = p1.z;
			double qx = p2.x, qy = p2.y, qz = p2.z;

			var det = ax * (by * qz - bz * qy) - ay * (bx * qz - bz * qx) + az * (bx * qy - by * qx);
			volume += det;

			cx += det * (ax + bx + qx);
			cy += det * (ay + by + qy);
			cz += det * (az + bz + qz);

			xx += det * (ax * ax + bx * bx + qx * qx + ax * bx + bx * qx + qx * ax);
			yy += det * (ay * ay + by * by + qy * qy + ay * by + by * qy + qy * ay);
			zz += det * (az * az + bz * bz + qz * qz + az * bz + bz * qz + qz * az);
			xy += det * (2 * ax * ay + 2 * bx * by + 2 * qx * qy + ax * by + bx * ay + bx * qy + qx * by + qx * ay + ax * qy);
			yz += det * (2 * ay * az + 2 * by * bz + 2 * qy * qz + ay * bz + by * az + by * qz + qy * bz + qy * az + ay * qz);
			zx += det * (2 * az * ax + 2 * bz * bx + 2 * qz * qx + az * bx + bz * ax + bz * qx + qz * bx + qz * ax + az * qx);
		}

		if ( volume <= 1e-12 ) return default;

		var v = volume / 6.0;
		var center = new NVector3( (float)(cx / (4 * volume)), (float)(cy / (4 * volume)), (float)(cz / (4 * volume)) );
		var mass = density * Units.CubicMetresPerCubicInch * v;
		var k = density * Units.CubicMetresPerCubicInch / 60.0;
		xx *= k; yy *= k; zz *= k;
		xy *= k / 2; yz *= k / 2; zx *= k / 2;

		var io = new Matrix4x4(
			(float)(yy + zz), (float)-xy, (float)-zx, 0,
			(float)-xy, (float)(xx + zz), (float)-yz, 0,
			(float)-zx, (float)-yz, (float)(xx + yy), 0,
			0, 0, 0, 1 );
		var result = new MassProperties { Mass = (float)mass, Center = center, Inertia = io };
		result.Inertia = Subtract( io, Steiner( (float)mass, center ) );
		return result;
	}

	public static MassProperties operator +( in MassProperties a, in MassProperties b )
	{
		var mass = a.Mass + b.Mass;
		if ( mass <= 0 ) return a.Mass >= 0 ? a : b;

		var center = (a.Center * a.Mass + b.Center * b.Mass) / mass;
		var inertia = Add( Add( a.Inertia, Steiner( a.Mass, a.Center - center ) ), Add( b.Inertia, Steiner( b.Mass, b.Center - center ) ) );
		return new MassProperties { Mass = mass, Center = center, Inertia = inertia };
	}

	public readonly MassProperties WithMass( float mass )
	{
		var scale = Mass > 0 ? mass / Mass : 0;
		var r = this;
		r.Mass = mass;
		r.Inertia = Scale( Inertia, scale );
		r.Inertia.M44 = 1;
		return r;
	}

	public readonly (Vector3 Moments, Rotation Axes) Principal()
	{
		double[,] a =
		{
			{ Inertia.M11, Inertia.M12, Inertia.M13 },
			{ Inertia.M12, Inertia.M22, Inertia.M23 },
			{ Inertia.M13, Inertia.M23, Inertia.M33 },
		};
		double[,] v = { { 1, 0, 0 }, { 0, 1, 0 }, { 0, 0, 1 } };

		for ( int sweep = 0; sweep < 32; sweep++ )
		{
			var off = Math.Abs( a[0, 1] ) + Math.Abs( a[0, 2] ) + Math.Abs( a[1, 2] );
			if ( off < 1e-12 * (Math.Abs( a[0, 0] ) + Math.Abs( a[1, 1] ) + Math.Abs( a[2, 2] ) + 1e-30) ) break;

			for ( int p = 0; p < 2; p++ )
				for ( int q = p + 1; q < 3; q++ )
				{
					if ( Math.Abs( a[p, q] ) < 1e-30 ) continue;
					var theta = (a[q, q] - a[p, p]) / (2 * a[p, q]);
					var t = Math.Sign( theta ) / (Math.Abs( theta ) + Math.Sqrt( theta * theta + 1 ));
					if ( theta == 0 ) t = 1;
					var c = 1 / Math.Sqrt( t * t + 1 );
					var s = t * c;

					for ( int k = 0; k < 3; k++ )
					{
						var akp = a[k, p];
						var akq = a[k, q];
						a[k, p] = c * akp - s * akq;
						a[k, q] = s * akp + c * akq;
					}
					for ( int k = 0; k < 3; k++ )
					{
						var apk = a[p, k];
						var aqk = a[q, k];
						a[p, k] = c * apk - s * aqk;
						a[q, k] = s * apk + c * aqk;
					}
					for ( int k = 0; k < 3; k++ )
					{
						var vkp = v[k, p];
						var vkq = v[k, q];
						v[k, p] = c * vkp - s * vkq;
						v[k, q] = s * vkp + c * vkq;
					}
				}
		}

		var x = new Vector3( (float)v[0, 0], (float)v[1, 0], (float)v[2, 0] );
		var y = new Vector3( (float)v[0, 1], (float)v[1, 1], (float)v[2, 1] );
		var z = Vector3.Cross( x, y );
		var moments = new Vector3( (float)a[0, 0], (float)a[1, 1], (float)a[2, 2] );
		var matrix = new Matrix4x4( x.x, x.y, x.z, 0, y.x, y.y, y.z, 0, z.x, z.y, z.z, 0, 0, 0, 0, 1 );
		var rotation = new Rotation { _quat = Quaternion.Normalize( Quaternion.CreateFromRotationMatrix( matrix ) ) };
		return (moments, rotation);
	}

	public static Matrix4x4 FromPrincipal( Vector3 moments, Rotation axes ) => Rotate( Diagonal( moments.x, moments.y, moments.z ), axes );

	static Matrix4x4 Diagonal( float x, float y, float z ) => new( x, 0, 0, 0, 0, y, 0, 0, 0, 0, z, 0, 0, 0, 0, 1 );

	static Matrix4x4 Rotate( in Matrix4x4 local, Rotation rotation )
	{
		// System.Numerics matrices are row-vector: R here maps v (row) to v R; the tensor is R^T I R in that convention
		var r = Matrix4x4.CreateFromQuaternion( rotation._quat );
		var result = Matrix4x4.Transpose( r ) * local * r;
		result.M44 = 1;
		return result;
	}

	static Matrix4x4 Steiner( float mass, NVector3 d )
	{
		var d2 = d.LengthSquared();
		return new Matrix4x4(
			mass * (d2 - d.X * d.X), -mass * d.X * d.Y, -mass * d.X * d.Z, 0,
			-mass * d.X * d.Y, mass * (d2 - d.Y * d.Y), -mass * d.Y * d.Z, 0,
			-mass * d.X * d.Z, -mass * d.Y * d.Z, mass * (d2 - d.Z * d.Z), 0,
			0, 0, 0, 0 );
	}

	static Matrix4x4 Add( in Matrix4x4 a, in Matrix4x4 b )
	{
		var r = a + b;
		r.M44 = 1;
		return r;
	}

	static Matrix4x4 Subtract( in Matrix4x4 a, in Matrix4x4 b )
	{
		var r = a - b;
		r.M44 = 1;
		return r;
	}

	static Matrix4x4 Scale( in Matrix4x4 a, float s ) => a * s;
}
