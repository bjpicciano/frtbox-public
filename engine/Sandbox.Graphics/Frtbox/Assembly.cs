using System.Runtime.CompilerServices;

// Our launcher's assembly, which upstream's Assembly.cs names sbox-launcher, and the managed backend, which calls the managed callbacks native would
[assembly: InternalsVisibleTo( "frtbox-launcher" )]
[assembly: InternalsVisibleTo( "Frtbox.Backend" )]
