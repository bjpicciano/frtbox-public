using Facepunch.ActionGraphs;
using Sandbox;

namespace Editor.ActionGraphs;

// The graph editor needs Facepunch's proprietary ActionGraph runtime, which engine/Frtbox.ActionGraphs only stands in
// for, yet every project's editor code references this package, so it must compile. Its .sbproj wraps the upstream files
// that don't need graphs in `#if true` and every other .cs file in `#if false`; the compiler takes the first directive whose
// key the path ends with, so the catch-all ".cs" must stay last.

// Stands in for the graph editor's node property (Properties.cs, not compiled) that TypeControlWidget checks for.
internal abstract class SerializedNodeProperty : SerializedProperty
{
	public abstract Node.Property Target { get; }
}
