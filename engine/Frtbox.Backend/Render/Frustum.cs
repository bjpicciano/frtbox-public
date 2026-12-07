using System;
using Frtbox.Backend.Bindings;
using N = System.Numerics;

namespace Frtbox.Backend.Render;

// Matrices are native's column-vector ones (managed transposes them); the field of view is horizontal, as the engine's is
internal sealed class Frustum : NativeObject, ICFrustum
{
	global::Vector3 origin;
	global::Angles angles;
	global::Vector3 forward = new( 1, 0, 0 ), left = new( 0, 1, 0 ), up = new( 0, 0, 1 );
	float near = 1, far = 10000, fov = 90, aspect = 1, orthoWidth = 1, orthoHeight = 1, width = 1, height = 1;
	bool ortho;
	N.Matrix4x4 view = N.Matrix4x4.Identity, proj = N.Matrix4x4.Identity, reverseProj = N.Matrix4x4.Identity;

	void Placement( global::Vector3 position, global::Angles a, float n, float f )
	{
		origin = position;
		angles = a;
		var r = global::Rotation.From( a );
		forward = r.Forward;
		left = r.Left;
		up = r.Up;
		near = MathF.Max( 0.001f, n );
		far = MathF.Max( near + 0.001f, f );
	}

	void Build()
	{
		var right = -left;
		view = new N.Matrix4x4(
			right.x, right.y, right.z, -right.Dot( origin ),
			up.x, up.y, up.z, -up.Dot( origin ),
			forward.x, forward.y, forward.z, -forward.Dot( origin ),
			0, 0, 0, 1 );

		float sx, sy;
		if ( ortho )
		{
			sx = 2 / MathF.Max( 0.001f, orthoWidth );
			sy = 2 / MathF.Max( 0.001f, orthoHeight );
			float d = far - near;
			proj = new N.Matrix4x4( sx, 0, 0, 0, 0, sy, 0, 0, 0, 0, 1 / d, -near / d, 0, 0, 0, 1 );
			reverseProj = new N.Matrix4x4( sx, 0, 0, 0, 0, sy, 0, 0, 0, 0, -1 / d, far / d, 0, 0, 0, 1 );
			return;
		}

		float tanH = MathF.Tan( Math.Clamp( fov, 0.01f, 179.9f ) * 0.5f * MathF.PI / 180 );
		sx = 1 / tanH;
		sy = sx * MathF.Max( 0.0001f, aspect );
		float r = far / (far - near);
		proj = new N.Matrix4x4( sx, 0, 0, 0, 0, sy, 0, 0, 0, 0, r, -near * r, 0, 0, 1, 0 );
		float q = near / (far - near);
		reverseProj = new N.Matrix4x4( sx, 0, 0, 0, 0, sy, 0, 0, 0, 0, -q, far * q, 0, 0, 1, 0 );
	}

	static global::Matrix M( N.Matrix4x4 m ) => new() { _numerics = m };

	static N.Vector4 Apply( in N.Matrix4x4 m, global::Vector3 p ) => new(
		m.M11 * p.x + m.M12 * p.y + m.M13 * p.z + m.M14,
		m.M21 * p.x + m.M22 * p.y + m.M23 * p.z + m.M24,
		m.M31 * p.x + m.M32 * p.y + m.M33 * p.z + m.M34,
		m.M41 * p.x + m.M42 * p.y + m.M43 * p.z + m.M44 );

	N.Matrix4x4 ViewProj => Mul( proj, view );
	N.Matrix4x4 ReverseViewProj => Mul( reverseProj, view );

	static N.Matrix4x4 Mul( in N.Matrix4x4 a, in N.Matrix4x4 b ) => N.Matrix4x4.Transpose( N.Matrix4x4.Transpose( b ) * N.Matrix4x4.Transpose( a ) );

	static N.Matrix4x4 Inverse( in N.Matrix4x4 m ) => N.Matrix4x4.Invert( m, out var i ) ? i : N.Matrix4x4.Identity;

	void ICFrustum.Delete() => Free();

	void ICFrustum.InitCamera( global::Vector3 position, global::Angles a, float n, float f, float fieldOfView, float aspectRatio, float blX, float blY, float trX, float trY )
		=> ((ICFrustum)this).InitCamera( position, a, n, f, fieldOfView, aspectRatio );

	void ICFrustum.InitCamera( global::Vector3 position, global::Angles a, float n, float f, float fieldOfView, float aspectRatio )
	{
		Placement( position, a, n, f );
		ortho = false;
		fov = fieldOfView;
		aspect = aspectRatio > 0 ? aspectRatio : 1;
		Build();
	}

	void ICFrustum.InitOrthoCamera( global::Vector3 position, global::Angles a, float n, float f, float w, float h )
	{
		Placement( position, a, n, f );
		ortho = true;
		orthoWidth = w;
		orthoHeight = h;
		aspect = h > 0 ? w / h : 1;
		Build();
	}

	void ICFrustum.SetCameraWidthHeight( float w, float h ) { width = w; height = h; }

	void ICFrustum.BuildFrustumFromVectors( global::Vector3 position, float n, float f, float fieldOfView, float aspectRatio, global::Vector3 fwd, global::Vector3 lft, global::Vector3 u )
	{
		origin = position;
		forward = fwd.Normal;
		left = lft.Normal;
		up = u.Normal;
		angles = global::Rotation.LookAt( forward, up ).Angles();
		near = MathF.Max( 0.001f, n );
		far = MathF.Max( near + 0.001f, f );
		ortho = false;
		fov = fieldOfView;
		aspect = aspectRatio > 0 ? aspectRatio : 1;
		Build();
	}

	global::Matrix ICFrustum.GetView() => M( view );
	global::Matrix ICFrustum.GetProj() => M( proj );
	global::Matrix ICFrustum.GetInvProj() => M( Inverse( proj ) );
	global::Matrix ICFrustum.GetReverseZProj() => M( reverseProj );
	global::Matrix ICFrustum.GetInvReverseZProj() => M( Inverse( reverseProj ) );
	global::Matrix ICFrustum.GetViewProj() => M( ViewProj );
	global::Matrix ICFrustum.GetInvViewProj() => M( Inverse( ViewProj ) );
	global::Matrix ICFrustum.GetInvReverseZViewProj() => M( Inverse( ReverseViewProj ) );
	global::Matrix ICFrustum.GetInvReverseZViewProjTranspose() => M( N.Matrix4x4.Transpose( Inverse( ReverseViewProj ) ) );
	global::Matrix ICFrustum.GetReverseZViewProj() => M( ReverseViewProj );
	global::Matrix ICFrustum.GetReverseZViewProjTranspose() => M( N.Matrix4x4.Transpose( ReverseViewProj ) );

	bool ICFrustum.BoundingVolumeIntersectsFrustum( global::BBox box )
	{
		var m = ViewProj;
		Span<N.Vector4> c = stackalloc N.Vector4[8];
		for ( int i = 0; i < 8; i++ )
			c[i] = Apply( m, new global::Vector3( (i & 1) != 0 ? box.Maxs.x : box.Mins.x, (i & 2) != 0 ? box.Maxs.y : box.Mins.y, (i & 4) != 0 ? box.Maxs.z : box.Mins.z ) );
		for ( int plane = 0; plane < 6; plane++ )
		{
			bool allOut = true;
			for ( int i = 0; i < 8 && allOut; i++ )
			{
				var v = c[i];
				allOut = plane switch
				{
					0 => v.X < -v.W,
					1 => v.X > v.W,
					2 => v.Y < -v.W,
					3 => v.Y > v.W,
					4 => v.Z < 0,
					_ => v.Z > v.W,
				};
			}
			if ( allOut ) return false;
		}
		return true;
	}

	bool ICFrustum.ScreenTransform( global::Vector3 world, out global::Vector3 result )
	{
		var c = Apply( ViewProj, world );
		bool behind = c.W < 0.001f;
		float w = MathF.Abs( c.W ) < 0.001f ? 0.001f : c.W;
		result = new global::Vector3( c.X / w, c.Y / w, c.Z / w );
		return behind;
	}

	void ICFrustum.WorldToView( global::Vector3 world, out global::Vector2 result )
	{
		((ICFrustum)this).ScreenTransform( world, out var r );
		result = new global::Vector2( r.x, r.y );
	}

	void ICFrustum.ViewToWorld( global::Vector2 v, out global::Vector3 world )
	{
		var inv = Inverse( ViewProj );
		var p = N.Vector4.Transform( new N.Vector4( v.x, v.y, 0, 1 ), N.Matrix4x4.Transpose( inv ) );
		world = MathF.Abs( p.W ) < 1e-6f ? origin : new global::Vector3( p.X / p.W, p.Y / p.W, p.Z / p.W );
	}

	bool ICFrustum.IsOrthographic() => ortho;
	global::Vector3 ICFrustum.GetCameraPosition() => origin;
	global::Angles ICFrustum.GetCameraAngles() => angles;
	float ICFrustum.GetCameraNearPlane() => near;
	float ICFrustum.GetCameraFarPlane() => far;
	float ICFrustum.GetCameraFOV() => fov;
	float ICFrustum.GetCameraAspect() => aspect;

	void ICFrustum.GetPlane( int index, out global::Vector3 normal, out float distance )
	{
		var m = ViewProj;
		var r0 = new N.Vector4( m.M11, m.M12, m.M13, m.M14 );
		var r1 = new N.Vector4( m.M21, m.M22, m.M23, m.M24 );
		var r2 = new N.Vector4( m.M31, m.M32, m.M33, m.M34 );
		var r3 = new N.Vector4( m.M41, m.M42, m.M43, m.M44 );
		var p = index switch { 0 => r3 + r0, 1 => r3 - r0, 2 => r3 + r1, 3 => r3 - r1, 4 => r2, _ => r3 - r2 };
		var n = new global::Vector3( p.X, p.Y, p.Z );
		float len = MathF.Max( 1e-6f, n.Length );
		normal = n / len;
		distance = -p.W / len;
	}

	float ICFrustum.ComputeScreenSize( global::Vector3 center, float radius )
	{
		if ( ortho ) return Math.Clamp( 2 * radius / MathF.Max( 0.001f, orthoHeight ), 0, 1 );
		float depth = MathF.Max( near, (center - origin).Dot( forward ) );
		float tanV = MathF.Tan( Math.Clamp( fov, 0.01f, 179.9f ) * 0.5f * MathF.PI / 180 ) / MathF.Max( 0.0001f, aspect );
		return Math.Clamp( radius / (depth * tanV), 0, 1 );
	}
}

internal sealed class FrustumFactory : ICFrustumStatic
{
	ICFrustum ICFrustumStatic.Create() => new Frustum();
}
