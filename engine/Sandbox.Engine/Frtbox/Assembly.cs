using System.Runtime.CompilerServices;

// Our launchers' assemblies, which upstream's Assembly.cs names sbox-*
[assembly: InternalsVisibleTo( "frtbox" )]
[assembly: InternalsVisibleTo( "frtbox-dev" )]
[assembly: InternalsVisibleTo( "frtbox-launcher" )]
[assembly: InternalsVisibleTo( "frtbox-server" )]
[assembly: InternalsVisibleTo( "frtbox-standalone" )]
[assembly: InternalsVisibleTo( "frtbox-standalone-server" )]
