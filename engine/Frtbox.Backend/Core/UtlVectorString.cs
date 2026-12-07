using System.Collections.Generic;
using Frtbox.Backend.Bindings;

namespace Frtbox.Backend.Core;

internal sealed class UtlVectorString : NativeObject, ICUtlVectorString
{
	readonly List<string> items;

	public UtlVectorString( int capacity = 0 ) => items = new List<string>( capacity > 0 ? capacity : 0 );

	public List<string> Items => items;

	int ICUtlVectorString.Count()
	{
		lock ( items ) return items.Count;
	}

	void ICUtlVectorString.SetCount( int count )
	{
		lock ( items )
		{
			if ( count < 0 ) count = 0;
			if ( count < items.Count ) items.RemoveRange( count, items.Count - count );
			while ( items.Count < count ) items.Add( "" );
		}
	}

	string ICUtlVectorString.Element( int i )
	{
		lock ( items ) return i >= 0 && i < items.Count ? items[i] : "";
	}

	void ICUtlVectorString.DeleteThis() { }

	sealed class Factory : ICUtlVectorStringStatic
	{
		ICUtlVectorString ICUtlVectorStringStatic.Create( int growsize, int initialcapacity ) => new UtlVectorString( initialcapacity );
	}
}
