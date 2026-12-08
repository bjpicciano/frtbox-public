namespace Sandbox.Network;

internal partial class NetworkSystem
{
	// A host sending each of many players its own RPCs would otherwise test every connection per send, a cost that grows with the square of the player count. A filter's Named connection passes its own test and no other does, so looking it up finds the same recipients.
	HostCandidates HostRecipientCandidates( Connection.Filter? filter ) => new( _connections, filter?.Named );

	// A struct enumerable, so the send path allocates no enumerator
	internal readonly struct HostCandidates
	{
		readonly HashSet<Connection> _connections;
		readonly Connection _named;

		public HostCandidates( HashSet<Connection> connections, Connection named )
		{
			_connections = connections;
			_named = named;
		}

		public Enumerator GetEnumerator() => new( _connections, _named );

		internal struct Enumerator
		{
			HashSet<Connection>.Enumerator _all;
			readonly Connection _named;
			bool _namedPending;

			public Enumerator( HashSet<Connection> connections, Connection named )
			{
				_named = named;

				if ( named is null )
					_all = connections.GetEnumerator();
				else
					_namedPending = connections.Contains( named );
			}

			public Connection Current { get; private set; }

			public bool MoveNext()
			{
				if ( _named is null )
				{
					if ( !_all.MoveNext() ) return false;

					Current = _all.Current;
					return true;
				}

				if ( !_namedPending ) return false;

				_namedPending = false;
				Current = _named;
				return true;
			}
		}
	}
}
