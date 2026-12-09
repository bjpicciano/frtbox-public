using Frtbox.Box3D;
using CollisionRules = Sandbox.Physics.CollisionRules;

namespace Frtbox.Backend.Physics;

// Box3D pairs two shapes when each one's mask holds the other's category, so with symmetric rules its broad phase decides exactly what the rules do
internal sealed class CollisionFilter
{
	public const int MaxClasses = 31;
	const int SensorShift = 32;

	public const ulong QueryBit = 1ul << 31;

	public static b3QueryFilter Query => new() { categoryBits = QueryBit, maskBits = ulong.MaxValue };

	readonly object sync = new();
	CollisionRules rules = new();
	HashSet<uint> ruleTags;
	readonly Dictionary<string, int> classByKey = [];
	readonly List<HashSet<uint>> classTags = [];
	readonly ulong[] collideMask = new ulong[MaxClasses];
	readonly ulong[] touchMask = new ulong[MaxClasses];
	int version;
	bool rulesChanged = true;
	bool classesChanged;
	bool overflowLogged;

	public CollisionFilter()
	{
		RebuildRuleTags();
	}

	public bool Changed => rulesChanged || classesChanged;

	public CollisionRules Rules => rules;

	public void SetRules( string json )
	{
		var next = new CollisionRules();
		if ( !string.IsNullOrWhiteSpace( json ) ) next.Deserialize( json );
		lock ( sync )
		{
			rules = next;
			RebuildRuleTags();
			rulesChanged = true;
		}
	}

	void RebuildRuleTags()
	{
		ruleTags = [];
		foreach ( var token in rules.RuntimeTags ) ruleTags.Add( token.Value );
	}

	public bool Update( List<PhysicsBody> all, IEnumerable<PhysicsBody> changed )
	{
		lock ( sync )
		{
			if ( rulesChanged )
			{
				rulesChanged = false;
				classByKey.Clear();
				classTags.Clear();
				version++;
				foreach ( var body in all )
					foreach ( var shape in body.Shapes )
						Assign( shape );
				RebuildMasks();
				classesChanged = false;
				return true;
			}

			foreach ( var body in changed )
				foreach ( var shape in body.Shapes )
					if ( shape.FilterVersion != version ) Assign( shape );

			if ( classesChanged )
			{
				RebuildMasks();
				classesChanged = false;
				return true;
			}

			return false;
		}
	}

	public int ClassOf( PhysicsShape shape )
	{
		lock ( sync )
		{
			if ( shape.FilterVersion != version ) Assign( shape );
			return shape.FilterClass;
		}
	}

	void Assign( PhysicsShape shape )
	{
		var tags = new HashSet<uint>();
		foreach ( var tag in shape.Tags.All )
			if ( ruleTags.Contains( tag ) ) tags.Add( tag );

		var sorted = new List<uint>( tags );
		sorted.Sort();
		var key = string.Join( ',', sorted );

		if ( !classByKey.TryGetValue( key, out var index ) )
		{
			if ( classTags.Count < MaxClasses )
			{
				index = classTags.Count;
				classTags.Add( tags );
			}
			else
			{
				index = MaxClasses - 1;
				classTags[index].UnionWith( tags );
				if ( !overflowLogged )
				{
					overflowLogged = true;
					Runtime.Log( $"Physics: more than {MaxClasses} combinations of collision tags; the rest share one layer, and collide by the union of their tags" );
				}
			}

			classByKey[key] = index;
			classesChanged = true;
		}

		shape.FilterClass = index;
		shape.FilterVersion = version;
	}

	void RebuildMasks()
	{
		for ( int i = 0; i < classTags.Count; i++ )
		{
			ulong collide = 0, touch = 0;
			for ( int j = 0; j < classTags.Count; j++ )
			{
				var result = rules.GetCollisionRule( classTags[i], classTags[j] );
				if ( result == CollisionRules.Result.Collide ) collide |= 1ul << j;
				if ( result != CollisionRules.Result.Ignore ) touch |= 1ul << j;
			}

			collideMask[i] = collide;
			touchMask[i] = touch;
		}
	}

	public CollisionRules.Result RuleBetween( PhysicsShape a, PhysicsShape b )
	{
		var left = new HashSet<uint>( a.Tags.All.ToArray() );
		var right = new HashSet<uint>( b.Tags.All.ToArray() );
		return rules.GetCollisionRule( left, right );
	}

	public b3Filter FilterOf( PhysicsShape shape )
	{
		lock ( sync )
		{
			if ( shape.FilterVersion != version )
			{
				Assign( shape );
				if ( classesChanged ) RebuildMasks();
			}

			var c = shape.FilterClass;
			if ( shape.IsSensor )
				return new b3Filter { categoryBits = 1ul << (SensorShift + c), maskBits = touchMask[c] | QueryBit };
			return new b3Filter { categoryBits = 1ul << c, maskBits = collideMask[c] | (touchMask[c] << SensorShift) | QueryBit };
		}
	}

	public bool Collides( int a, int b )
	{
		lock ( sync ) return a >= 0 && b >= 0 && (collideMask[a] & (1ul << b)) != 0;
	}
}
