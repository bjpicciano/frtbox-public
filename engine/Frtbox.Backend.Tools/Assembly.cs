using System.Runtime.CompilerServices;
using Frtbox.Backend;

// The editor and the content tools bind the tool sets; nothing else should load this assembly or Sandbox.Tools
[assembly: BackendModule( HostMode.Editor | HostMode.Tool )]

[assembly: InternalsVisibleTo( "Sandbox.Test.Engine" )]
