using System.Runtime.CompilerServices;

// Our server launchers' assemblies (upstream's Assembly.cs names Sbox-Server) and the managed backend
[assembly: InternalsVisibleTo( "frtbox-server" )]
[assembly: InternalsVisibleTo( "frtbox-standalone-server" )]
[assembly: InternalsVisibleTo( "Frtbox.Backend" )]
