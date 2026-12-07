
if ( args.Length == 4 && args[0] == "qt" )
{
	return Facepunch.InteropGen.Program.ProcessQtDefinitionFile( args[1], args[2], args[3] ) ? 0 : 1;
}

if ( args.Length == 2 && args[0] == "managed" )
{
	return Facepunch.InteropGen.Program.ProcessManifest( args[1], skipNative: true ) ? 0 : 1;
}

System.Console.Error.WriteLine( "usage: Frtbox.InteropGen.Cli qt <file.def> <bindings.json> <output dir>" );
System.Console.Error.WriteLine( "       Frtbox.InteropGen.Cli managed <dir holding manifest.def>" );
return 2;
