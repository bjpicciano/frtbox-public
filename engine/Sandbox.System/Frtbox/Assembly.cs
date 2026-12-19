using System.Runtime.CompilerServices;

// Our launcher's and server launchers' assemblies (upstream's Assembly.cs names sbox-launcher and Sbox-Server) and the managed backend
[assembly: InternalsVisibleTo( "frtbox-launcher" )]
[assembly: InternalsVisibleTo( "frtbox-server" )]
[assembly: InternalsVisibleTo( "frtbox-standalone-server" )]
[assembly: InternalsVisibleTo( "Frtbox.Backend" )]
