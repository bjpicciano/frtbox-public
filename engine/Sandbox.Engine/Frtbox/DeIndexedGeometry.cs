namespace Frtbox;

// Borealis draws no indexed geometry with a shader that expands primitives (ShaderDrawer.Draw), and point and line shaders do: indexed points and lines are drawn from one vertex an index, in index order.
internal static class DeIndexedGeometry
{
	public static bool Applies( Graphics.PrimitiveType type ) => type is Graphics.PrimitiveType.Points or Graphics.PrimitiveType.Lines;

	public static Span<T> Expand<T>( ReadOnlySpan<T> vertices, ReadOnlySpan<int> indices ) where T : unmanaged
	{
		var ordered = new T[indices.Length];
		for ( var i = 0; i < indices.Length; i++ ) ordered[i] = vertices[indices[i]];
		return ordered;
	}
}
