namespace Frtbox.Backend.Physics;

// The 3D counterpart of upstream's PhysicsBody2d.Buoyancy
internal static class Buoyancy
{
	public static void Apply( PhysicsBody body, Vector3 planeOrigin, Vector3 planeNormal, float fluidDensity, float linearDrag, float angularDrag, Vector3 fluidVelocity, Vector3 gravity, float dt )
	{
		if ( fluidDensity <= 0 || dt <= 0 || !body.IsDynamic || !body.Enabled ) return;
		if ( planeNormal.LengthSquared < 1e-6f ) return;
		var normal = planeNormal.Normal;

		var tx = body.Transform;
		double total = 0, submerged = 0;
		var centroid = Vector3.Zero;
		var vertices = new List<Vector3>();
		var indices = new List<int>();

		foreach ( var shape in body.Shapes )
		{
			if ( shape.Trigger || shape.Kind is ShapeKind.Mesh or ShapeKind.HeightField ) continue;
			vertices.Clear();
			indices.Clear();
			shape.Triangulate( vertices, indices );
			for ( int i = 0; i < vertices.Count; i++ ) vertices[i] = tx.PointToWorld( vertices[i] );
			total += shape.Volume();

			for ( int i = 0; i + 2 < indices.Count; i += 3 )
				ClipBelow( vertices[indices[i]], vertices[indices[i + 1]], vertices[indices[i + 2]], planeOrigin, normal, ref submerged, ref centroid );
		}

		if ( total <= 0 || submerged <= 0 ) return;

		var center = centroid / (float)submerged;
		var fraction = (float)Math.Clamp( submerged / total, 0, 1 );
		var mass = body.Mass;

		var displacedMass = fluidDensity * Units.CubicMetresPerCubicInch * (float)total;
		const float minSubmergedFraction = 0.4f;
		displacedMass = MathF.Min( displacedMass, mass / minSubmergedFraction );

		var gravityScale = body.GravityEnabled ? body.GravityScale : 0;
		body.Impulse( -(displacedMass * fraction * gravityScale * dt) * gravity, center );

		var relative = body.LinearVelocity - fluidVelocity;
		var size = MathF.Cbrt( (float)total ) * Units.MetresPerInch;
		var sizeDragScale = 1 / MathF.Max( size, 0.01f );

		const float linearDragScale = 30;
		var linearFactor = Math.Clamp( linearDrag * linearDragScale * fraction * sizeDragScale * dt, 0, 1 );
		if ( linearFactor > 0 ) body.Impulse( -linearFactor * mass * relative, null );

		const float angularDragScale = 15;
		var angularFactor = Math.Clamp( angularDrag * angularDragScale * fraction * dt, 0, 1 );
		if ( angularFactor > 0 ) body.SetState( BodyChange.Velocity, angular: body.AngularVelocity * (1 - angularFactor) );

		var g = gravity.Length;
		if ( g < 1e-6f ) return;
		var up = gravity * (-1 / g);
		var rise = Vector3.Dot( body.LinearVelocity - fluidVelocity, up );
		if ( rise <= 0 ) return;

		const float quadraticDragPerMetre = 0.5f;
		var coefficient = quadraticDragPerMetre * Units.MetresPerInch * fraction * sizeDragScale;
		var riseFactor = 1 / (1 + coefficient * rise * dt) - 1;
		body.Impulse( mass * riseFactor * rise * up, null );
	}

	static void ClipBelow( Vector3 a, Vector3 b, Vector3 c, Vector3 origin, Vector3 normal, ref double volume, ref Vector3 centroid )
	{
		Span<Vector3> input = [a, b, c];
		Span<Vector3> output = stackalloc Vector3[4];
		int count = 0;
		for ( int i = 0; i < 3; i++ )
		{
			var p = input[i];
			var q = input[(i + 1) % 3];
			var dp = Vector3.Dot( p - origin, normal );
			var dq = Vector3.Dot( q - origin, normal );
			if ( dp <= 0 ) output[count++] = p;
			if ( (dp < 0) != (dq < 0) && dp != dq ) output[count++] = p + (q - p) * (dp / (dp - dq));
		}

		for ( int i = 1; i + 1 < count; i++ )
		{
			var p0 = output[0] - origin;
			var p1 = output[i] - origin;
			var p2 = output[i + 1] - origin;
			var v = Vector3.Dot( p0, Vector3.Cross( p1, p2 ) ) / 6;
			volume += v;
			centroid += (origin + output[0] + output[i] + output[i + 1]) * (0.25f * v);
		}
	}
}
