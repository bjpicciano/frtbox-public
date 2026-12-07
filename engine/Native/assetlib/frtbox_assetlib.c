// FBX keeps the meaning s&box gives it: Y-up right-handed axes, and no unit applied (positions stay in the file's units).
// ufbx doesn't move blend offsets by a node's geometry transform (3ds Max's object offset).

#include "ufbx.h"
#include "mikktspace.h"
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <math.h>
#include <stdio.h>

#if defined(_WIN32)
#define FRT_API __declspec(dllexport)
#else
#define FRT_API __attribute__((visibility("default")))
#endif

#define FRT_MAX_UV_SETS 8
#define FRT_MAX_BONES 4

typedef struct frt_vertex
{
	float position[3];
	float normal[3];
	float tangent[4];
	float uv[FRT_MAX_UV_SETS][2];
	float color[4];
	int32_t bones[FRT_MAX_BONES];
	float weights[FRT_MAX_BONES];
	// Corners of different control points must not weld where the mesh has blend shapes, which move vertices; 0 otherwise.
	int32_t source;
} frt_vertex;

typedef struct frt_morph
{
	char *name;
	double default_weight;
	int32_t keyframes, has_normals;
	size_t count;
	int32_t *vertices;
	float *positions, *normals;
} frt_morph;

typedef struct frt_surface
{
	int32_t node;
	char *material;
	int32_t uv_sets, has_normals, has_tangents, has_colors, bones_per_vertex;
	size_t vertex_count, index_count;
	frt_vertex *vertices;
	uint32_t *indices;
	size_t morph_count;
	frt_morph *morphs;
} frt_surface;

typedef struct frt_fbx
{
	ufbx_scene *scene;
	size_t node_count;
	ufbx_node **nodes;
	int32_t *parents;
	int32_t *index_of;
	size_t surface_count, surface_capacity;
	frt_surface *surfaces;
} frt_fbx;

static int32_t node_index( const frt_fbx *f, const ufbx_node *node )
{
	if ( !node || node->typed_id >= f->scene->nodes.count ) return -1;
	return f->index_of[node->typed_id];
}

static char *copy_string( ufbx_string s )
{
	char *c = (char *)malloc( s.length + 1 );
	if ( !c ) return NULL;
	memcpy( c, s.data, s.length );
	c[s.length] = 0;
	return c;
}

static frt_surface *add_surface( frt_fbx *f )
{
	if ( f->surface_count == f->surface_capacity )
	{
		size_t capacity = f->surface_capacity ? f->surface_capacity * 2 : 16;
		frt_surface *grown = (frt_surface *)realloc( f->surfaces, capacity * sizeof( frt_surface ) );
		if ( !grown ) return NULL;
		f->surfaces = grown;
		f->surface_capacity = capacity;
	}
	frt_surface *s = &f->surfaces[f->surface_count++];
	memset( s, 0, sizeof( *s ) );
	return s;
}

static char *channel_name( const ufbx_blend_deformer *deformer, const ufbx_blend_channel *channel )
{
	ufbx_string name = channel->name.length > 0 ? channel->name : channel->target_shape ? channel->target_shape->name : channel->name;
	size_t d = deformer->name.length;
	if ( d > 0 && name.length > d + 1 && name.data[d] == '.' && memcmp( name.data, deformer->name.data, d ) == 0 )
	{
		name.data += d + 1;
		name.length -= d + 1;
	}
	return copy_string( name );
}

static int read_morphs( frt_surface *s, const ufbx_mesh *mesh )
{
	size_t channels = 0;
	for ( size_t d = 0; d < mesh->blend_deformers.count; d++ ) channels += mesh->blend_deformers.data[d]->channels.count;
	if ( channels == 0 ) return 1;
	s->morphs = (frt_morph *)calloc( channels, sizeof( frt_morph ) );
	if ( !s->morphs ) return 0;

	for ( size_t d = 0; d < mesh->blend_deformers.count; d++ )
	{
		const ufbx_blend_deformer *deformer = mesh->blend_deformers.data[d];
		for ( size_t c = 0; c < deformer->channels.count; c++ )
		{
			const ufbx_blend_channel *channel = deformer->channels.data[c];
			const ufbx_blend_shape *shape = channel->target_shape;
			if ( !shape && channel->keyframes.count > 0 ) shape = channel->keyframes.data[channel->keyframes.count - 1].shape;
			if ( !shape ) continue;
			int normals = shape->num_offsets > 0 && shape->normal_offsets.count == shape->num_offsets;

			frt_morph *m = &s->morphs[s->morph_count];
			for ( int pass = 0; pass < 2; pass++ )
			{
				size_t k = 0;
				for ( size_t i = 0; i < s->vertex_count; i++ )
				{
					uint32_t at = ufbx_get_blend_shape_offset_index( shape, (size_t)s->vertices[i].source );
					if ( at == UFBX_NO_INDEX || at >= shape->position_offsets.count ) continue;
					ufbx_real w = at < shape->offset_weights.count ? shape->offset_weights.data[at] : 1.0;
					ufbx_vec3 p = shape->position_offsets.data[at];
					ufbx_vec3 nn = { 0, 0, 0 }; // not ufbx_zero_vec3: ufbx is a DLL, and data it exports isn't linked as functions are
					if ( normals ) nn = shape->normal_offsets.data[at];
					p.x *= w; p.y *= w; p.z *= w;
					nn.x *= w; nn.y *= w; nn.z *= w;
					if ( p.x == 0 && p.y == 0 && p.z == 0 && nn.x == 0 && nn.y == 0 && nn.z == 0 ) continue;
					if ( pass == 1 )
					{
						m->vertices[k] = (int32_t)i;
						m->positions[k * 3 + 0] = (float)p.x; m->positions[k * 3 + 1] = (float)p.y; m->positions[k * 3 + 2] = (float)p.z;
						m->normals[k * 3 + 0] = (float)nn.x; m->normals[k * 3 + 1] = (float)nn.y; m->normals[k * 3 + 2] = (float)nn.z;
					}
					k++;
				}
				if ( pass == 0 )
				{
					m->count = k;
					m->vertices = (int32_t *)malloc( ( k ? k : 1 ) * sizeof( int32_t ) );
					m->positions = (float *)malloc( ( k ? k : 1 ) * 3 * sizeof( float ) );
					m->normals = (float *)malloc( ( k ? k : 1 ) * 3 * sizeof( float ) );
					m->name = channel_name( deformer, channel );
					s->morph_count++; // counted before the check: frt_fbx_free frees what was allocated
					if ( !m->vertices || !m->positions || !m->normals || !m->name ) return 0;
				}
			}
			m->default_weight = channel->weight;
			m->keyframes = (int32_t)channel->keyframes.count;
			m->has_normals = normals;
		}
	}
	return 1;
}

static int read_part( frt_fbx *f, int32_t node, const ufbx_node *fbx_node, const ufbx_mesh *mesh, const ufbx_mesh_part *part, char *error, size_t error_size )
{
	if ( part->num_triangles == 0 ) return 1;
	size_t corners = part->num_triangles * 3;
	frt_vertex *v = (frt_vertex *)calloc( corners, sizeof( frt_vertex ) );
	uint32_t *tri = (uint32_t *)malloc( mesh->max_face_triangles * 3 * sizeof( uint32_t ) );
	if ( !v || !tri )
	{
		free( v );
		free( tri );
		snprintf( error, error_size, "out of memory" );
		return 0;
	}

	size_t uv_sets = mesh->uv_sets.count < FRT_MAX_UV_SETS ? mesh->uv_sets.count : FRT_MAX_UV_SETS;
	int has_tangents = mesh->vertex_tangent.exists && mesh->vertex_bitangent.exists && mesh->vertex_normal.exists;
	const ufbx_skin_deformer *skin = mesh->skin_deformers.count > 0 ? mesh->skin_deformers.data[0] : NULL;
	int bones_per_vertex = 0;
	int has_blend = mesh->blend_deformers.count > 0;

	size_t n = 0;
	for ( size_t fi = 0; fi < part->face_indices.count; fi++ )
	{
		ufbx_face face = mesh->faces.data[part->face_indices.data[fi]];
		uint32_t triangles = ufbx_triangulate_face( tri, mesh->max_face_triangles * 3, mesh, face );
		for ( uint32_t c = 0; c < triangles * 3; c++ )
		{
			uint32_t ix = tri[c];
			frt_vertex *o = &v[n++];
			if ( has_blend ) o->source = (int32_t)mesh->vertex_indices.data[ix];
			ufbx_vec3 p = ufbx_get_vertex_vec3( &mesh->vertex_position, ix );
			o->position[0] = (float)p.x; o->position[1] = (float)p.y; o->position[2] = (float)p.z;
			if ( mesh->vertex_normal.exists )
			{
				ufbx_vec3 nn = ufbx_get_vertex_vec3( &mesh->vertex_normal, ix );
				o->normal[0] = (float)nn.x; o->normal[1] = (float)nn.y; o->normal[2] = (float)nn.z;
			}
			if ( has_tangents )
			{
				ufbx_vec3 t = ufbx_get_vertex_vec3( &mesh->vertex_tangent, ix );
				ufbx_vec3 b = ufbx_get_vertex_vec3( &mesh->vertex_bitangent, ix );
				ufbx_vec3 nn = ufbx_get_vertex_vec3( &mesh->vertex_normal, ix );
				double cx = nn.y * t.z - nn.z * t.y, cy = nn.z * t.x - nn.x * t.z, cz = nn.x * t.y - nn.y * t.x;
				o->tangent[0] = (float)t.x; o->tangent[1] = (float)t.y; o->tangent[2] = (float)t.z;
				o->tangent[3] = cx * b.x + cy * b.y + cz * b.z < 0 ? -1.0f : 1.0f;
			}
			for ( size_t s = 0; s < uv_sets; s++ )
			{
				ufbx_vec2 uv = ufbx_get_vertex_vec2( &mesh->uv_sets.data[s].vertex_uv, ix );
				// FBX puts the UV origin at the bottom left, s&box at the top left
				o->uv[s][0] = (float)uv.x;
				o->uv[s][1] = (float)( 1.0 - uv.y );
			}
			if ( mesh->vertex_color.exists )
			{
				ufbx_vec4 col = ufbx_get_vertex_vec4( &mesh->vertex_color, ix );
				o->color[0] = (float)col.x; o->color[1] = (float)col.y; o->color[2] = (float)col.z; o->color[3] = (float)col.w;
			}
			if ( skin )
			{
				uint32_t vertex = mesh->vertex_indices.data[ix];
				if ( vertex < skin->vertices.count )
				{
					ufbx_skin_vertex sv = skin->vertices.data[vertex];
					uint32_t count = sv.num_weights < FRT_MAX_BONES ? sv.num_weights : FRT_MAX_BONES;
					double total = 0;
					for ( uint32_t k = 0; k < count; k++ ) total += skin->weights.data[sv.weight_begin + k].weight;
					for ( uint32_t k = 0; k < count; k++ )
					{
						ufbx_skin_weight w = skin->weights.data[sv.weight_begin + k];
						const ufbx_skin_cluster *cluster = w.cluster_index < skin->clusters.count ? skin->clusters.data[w.cluster_index] : NULL;
						o->bones[k] = cluster ? node_index( f, cluster->bone_node ) : -1;
						o->weights[k] = total > 0 ? (float)( w.weight / total ) : 0.0f;
					}
					if ( (int)count > bones_per_vertex ) bones_per_vertex = (int)count;
				}
			}
		}
	}
	free( tri );

	uint32_t *indices = (uint32_t *)malloc( n * sizeof( uint32_t ) );
	if ( !indices )
	{
		free( v );
		snprintf( error, error_size, "out of memory" );
		return 0;
	}
	ufbx_vertex_stream stream = { v, n, sizeof( frt_vertex ) };
	ufbx_error err;
	size_t unique = ufbx_generate_indices( &stream, 1, indices, n, NULL, &err );
	if ( err.type != UFBX_ERROR_NONE )
	{
		free( v );
		free( indices );
		snprintf( error, error_size, "welding vertices: %s", err.description.data );
		return 0;
	}

	frt_surface *s = add_surface( f );
	if ( !s )
	{
		free( v );
		free( indices );
		snprintf( error, error_size, "out of memory" );
		return 0;
	}
	s->node = node;
	const ufbx_material *material = part->index < fbx_node->materials.count ? fbx_node->materials.data[part->index]
		: part->index < mesh->materials.count ? mesh->materials.data[part->index] : NULL;
	s->material = material ? copy_string( material->name ) : copy_string( mesh->name );
	s->uv_sets = (int32_t)uv_sets;
	s->has_normals = mesh->vertex_normal.exists;
	s->has_tangents = has_tangents;
	s->has_colors = mesh->vertex_color.exists;
	s->bones_per_vertex = bones_per_vertex;
	s->vertex_count = unique;
	s->index_count = n;
	s->vertices = v;
	s->indices = indices;
	if ( has_blend && !read_morphs( s, mesh ) )
	{
		snprintf( error, error_size, "out of memory" );
		return 0;
	}
	return 1;
}

FRT_API void frt_fbx_free( frt_fbx *f )
{
	if ( !f ) return;
	for ( size_t i = 0; i < f->surface_count; i++ )
	{
		free( f->surfaces[i].material );
		free( f->surfaces[i].vertices );
		free( f->surfaces[i].indices );
		for ( size_t m = 0; m < f->surfaces[i].morph_count; m++ )
		{
			free( f->surfaces[i].morphs[m].name );
			free( f->surfaces[i].morphs[m].vertices );
			free( f->surfaces[i].morphs[m].positions );
			free( f->surfaces[i].morphs[m].normals );
		}
		free( f->surfaces[i].morphs );
	}
	free( f->surfaces );
	free( f->nodes );
	free( f->parents );
	free( f->index_of );
	ufbx_free_scene( f->scene );
	free( f );
}

FRT_API frt_fbx *frt_fbx_load( const void *data, size_t size, char *error, size_t error_size )
{
	ufbx_load_opts opts;
	memset( &opts, 0, sizeof( opts ) );
	// ufbx_axes_right_handed_y_up spelled out: ufbx is a DLL (engine/Tools/NativeDeps) and this is its only data export
	opts.target_axes.right = UFBX_COORDINATE_AXIS_POSITIVE_X;
	opts.target_axes.up = UFBX_COORDINATE_AXIS_POSITIVE_Y;
	opts.target_axes.front = UFBX_COORDINATE_AXIS_POSITIVE_Z;
	opts.space_conversion = UFBX_SPACE_CONVERSION_ADJUST_TRANSFORMS;
	opts.geometry_transform_handling = UFBX_GEOMETRY_TRANSFORM_HANDLING_MODIFY_GEOMETRY;
	opts.inherit_mode_handling = UFBX_INHERIT_MODE_HANDLING_COMPENSATE;
	opts.generate_missing_normals = true;
	opts.clean_skin_weights = true;
	opts.ignore_embedded = true; // materials come from the .vmdl: embedded textures are never used

	ufbx_error err;
	ufbx_scene *scene = ufbx_load_memory( data, size, &opts, &err );
	if ( !scene )
	{
		snprintf( error, error_size, "%s", err.description.data );
		return NULL;
	}

	frt_fbx *f = (frt_fbx *)calloc( 1, sizeof( frt_fbx ) );
	if ( !f )
	{
		ufbx_free_scene( scene );
		snprintf( error, error_size, "out of memory" );
		return NULL;
	}
	f->scene = scene;
	f->node_count = scene->nodes.count > 0 ? scene->nodes.count - 1 : 0;
	f->nodes = (ufbx_node **)calloc( f->node_count + 1, sizeof( ufbx_node * ) );
	f->parents = (int32_t *)calloc( f->node_count + 1, sizeof( int32_t ) );
	f->index_of = (int32_t *)calloc( scene->nodes.count + 1, sizeof( int32_t ) );
	if ( !f->nodes || !f->parents || !f->index_of )
	{
		frt_fbx_free( f );
		snprintf( error, error_size, "out of memory" );
		return NULL;
	}
	// ufbx lists the root first; it is the file itself, not a node of the scene
	size_t k = 0;
	for ( size_t i = 0; i < scene->nodes.count; i++ )
	{
		ufbx_node *node = scene->nodes.data[i];
		int keep = !node->is_root && k < f->node_count;
		if ( node->typed_id < scene->nodes.count ) f->index_of[node->typed_id] = keep ? (int32_t)k : -1;
		if ( keep ) f->nodes[k++] = node;
	}
	f->node_count = k;
	for ( size_t i = 0; i < f->node_count; i++ ) f->parents[i] = node_index( f, f->nodes[i]->parent );

	for ( size_t i = 0; i < f->node_count; i++ )
	{
		const ufbx_node *node = f->nodes[i];
		const ufbx_mesh *mesh = node->mesh;
		if ( !mesh ) continue;
		for ( size_t p = 0; p < mesh->material_parts.count; p++ )
		{
			if ( !read_part( f, (int32_t)i, node, mesh, &mesh->material_parts.data[p], error, error_size ) )
			{
				frt_fbx_free( f );
				return NULL;
			}
		}
	}
	return f;
}

FRT_API double frt_fbx_unit_meters( const frt_fbx *f ) { return f->scene->settings.unit_meters; }
FRT_API double frt_fbx_frame_rate( const frt_fbx *f ) { return f->scene->settings.frames_per_second; }

FRT_API int32_t frt_fbx_node_count( const frt_fbx *f ) { return (int32_t)f->node_count; }
FRT_API const char *frt_fbx_node_name( const frt_fbx *f, int32_t i ) { return f->nodes[i]->name.data; }
FRT_API int32_t frt_fbx_node_parent( const frt_fbx *f, int32_t i ) { return f->parents[i]; }
FRT_API int32_t frt_fbx_node_is_bone( const frt_fbx *f, int32_t i ) { return f->nodes[i]->bone != NULL; }

static void write_matrix( const ufbx_matrix *m, float *out )
{
	// Rows of a System.Numerics matrix
	for ( int c = 0; c < 4; c++ )
	{
		out[c * 3 + 0] = (float)m->cols[c].x;
		out[c * 3 + 1] = (float)m->cols[c].y;
		out[c * 3 + 2] = (float)m->cols[c].z;
	}
}

FRT_API void frt_fbx_node_local( const frt_fbx *f, int32_t i, float *out12 ) { write_matrix( &f->nodes[i]->node_to_parent, out12 ); }
FRT_API void frt_fbx_node_world( const frt_fbx *f, int32_t i, float *out12 ) { write_matrix( &f->nodes[i]->node_to_world, out12 ); }

FRT_API int32_t frt_fbx_node_is_skin_bone( const frt_fbx *f, int32_t i )
{
	const ufbx_node *node = f->nodes[i];
	for ( size_t d = 0; d < f->scene->skin_deformers.count; d++ )
	{
		const ufbx_skin_deformer *skin = f->scene->skin_deformers.data[d];
		for ( size_t c = 0; c < skin->clusters.count; c++ )
			if ( skin->clusters.data[c]->bone_node == node ) return 1;
	}
	return 0;
}

FRT_API int32_t frt_fbx_surface_count( const frt_fbx *f ) { return (int32_t)f->surface_count; }

FRT_API void frt_fbx_surface_info( const frt_fbx *f, int32_t s, int32_t *out8 )
{
	const frt_surface *x = &f->surfaces[s];
	out8[0] = x->node;
	out8[1] = x->uv_sets;
	out8[2] = x->has_normals;
	out8[3] = x->has_tangents;
	out8[4] = x->has_colors;
	out8[5] = x->bones_per_vertex;
	out8[6] = (int32_t)x->vertex_count;
	out8[7] = (int32_t)x->index_count;
}

FRT_API const char *frt_fbx_surface_material( const frt_fbx *f, int32_t s ) { return f->surfaces[s].material ? f->surfaces[s].material : ""; }

FRT_API void frt_fbx_surface_positions( const frt_fbx *f, int32_t s, float *out )
{
	const frt_surface *x = &f->surfaces[s];
	for ( size_t i = 0; i < x->vertex_count; i++ ) memcpy( out + i * 3, x->vertices[i].position, sizeof( float ) * 3 );
}

FRT_API void frt_fbx_surface_normals( const frt_fbx *f, int32_t s, float *out )
{
	const frt_surface *x = &f->surfaces[s];
	for ( size_t i = 0; i < x->vertex_count; i++ ) memcpy( out + i * 3, x->vertices[i].normal, sizeof( float ) * 3 );
}

FRT_API void frt_fbx_surface_tangents( const frt_fbx *f, int32_t s, float *out )
{
	const frt_surface *x = &f->surfaces[s];
	for ( size_t i = 0; i < x->vertex_count; i++ ) memcpy( out + i * 4, x->vertices[i].tangent, sizeof( float ) * 4 );
}

FRT_API void frt_fbx_surface_uvs( const frt_fbx *f, int32_t s, int32_t set, float *out )
{
	const frt_surface *x = &f->surfaces[s];
	for ( size_t i = 0; i < x->vertex_count; i++ ) memcpy( out + i * 2, x->vertices[i].uv[set], sizeof( float ) * 2 );
}

FRT_API void frt_fbx_surface_colors( const frt_fbx *f, int32_t s, float *out )
{
	const frt_surface *x = &f->surfaces[s];
	for ( size_t i = 0; i < x->vertex_count; i++ ) memcpy( out + i * 4, x->vertices[i].color, sizeof( float ) * 4 );
}

FRT_API void frt_fbx_surface_skin( const frt_fbx *f, int32_t s, int32_t *bones, float *weights )
{
	const frt_surface *x = &f->surfaces[s];
	int per = x->bones_per_vertex;
	for ( size_t i = 0; i < x->vertex_count; i++ )
		for ( int k = 0; k < per; k++ )
		{
			bones[i * per + k] = x->vertices[i].bones[k];
			weights[i * per + k] = x->vertices[i].weights[k];
		}
}

FRT_API void frt_fbx_surface_indices( const frt_fbx *f, int32_t s, int32_t *out )
{
	const frt_surface *x = &f->surfaces[s];
	for ( size_t i = 0; i < x->index_count; i++ ) out[i] = (int32_t)x->indices[i];
}

FRT_API int32_t frt_fbx_surface_morph_count( const frt_fbx *f, int32_t s ) { return (int32_t)f->surfaces[s].morph_count; }
FRT_API const char *frt_fbx_surface_morph_name( const frt_fbx *f, int32_t s, int32_t m ) { return f->surfaces[s].morphs[m].name ? f->surfaces[s].morphs[m].name : ""; }
FRT_API double frt_fbx_surface_morph_weight( const frt_fbx *f, int32_t s, int32_t m ) { return f->surfaces[s].morphs[m].default_weight; }

FRT_API void frt_fbx_surface_morph_info( const frt_fbx *f, int32_t s, int32_t m, int32_t *out3 )
{
	const frt_morph *x = &f->surfaces[s].morphs[m];
	out3[0] = (int32_t)x->count;
	out3[1] = x->keyframes;
	out3[2] = x->has_normals;
}

FRT_API void frt_fbx_surface_morph_deltas( const frt_fbx *f, int32_t s, int32_t m, int32_t *vertices, float *positions, float *normals )
{
	const frt_morph *x = &f->surfaces[s].morphs[m];
	memcpy( vertices, x->vertices, x->count * sizeof( int32_t ) );
	memcpy( positions, x->positions, x->count * 3 * sizeof( float ) );
	memcpy( normals, x->normals, x->count * 3 * sizeof( float ) );
}

// A node's mesh as the file's faces rather than triangles, which an editable mesh is made from. Faces of fewer than three corners are left out.
static const ufbx_mesh *node_mesh( const frt_fbx *f, int32_t node )
{
	return node >= 0 && (size_t)node < f->node_count ? f->nodes[node]->mesh : NULL;
}

static size_t polygon_material_count( const ufbx_node *node, const ufbx_mesh *mesh )
{
	size_t count = node->materials.count > mesh->materials.count ? node->materials.count : mesh->materials.count;
	return count > 0 ? count : 1;
}

FRT_API void frt_fbx_node_polygons_info( const frt_fbx *f, int32_t node, int32_t *out7 )
{
	memset( out7, 0, sizeof( int32_t ) * 7 );
	const ufbx_mesh *mesh = node_mesh( f, node );
	if ( !mesh ) return;
	size_t faces = 0, corners = 0;
	for ( size_t i = 0; i < mesh->faces.count; i++ )
	{
		if ( mesh->faces.data[i].num_indices < 3 ) continue;
		faces++;
		corners += mesh->faces.data[i].num_indices;
	}
	out7[0] = (int32_t)mesh->num_vertices;
	out7[1] = (int32_t)faces;
	out7[2] = (int32_t)corners;
	out7[3] = mesh->vertex_uv.exists;
	// Normals ufbx made up say nothing about which edges the file has hard
	out7[4] = mesh->vertex_normal.exists && !mesh->generated_normals;
	out7[5] = mesh->vertex_color.exists;
	out7[6] = (int32_t)polygon_material_count( f->nodes[node], mesh );
}

FRT_API const char *frt_fbx_node_polygon_material( const frt_fbx *f, int32_t node, int32_t index )
{
	const ufbx_mesh *mesh = node_mesh( f, node );
	if ( !mesh || index < 0 ) return "";
	const ufbx_node *fbx_node = f->nodes[node];
	const ufbx_material *material = (size_t)index < fbx_node->materials.count ? fbx_node->materials.data[index]
		: (size_t)index < mesh->materials.count ? mesh->materials.data[index] : NULL;
	return material ? material->name.data : mesh->name.data;
}

// Positions are per vertex; indices, uvs (2), normals (3) and colors (4) per corner, in face order. A null pointer skips its stream.
FRT_API void frt_fbx_node_polygons( const frt_fbx *f, int32_t node, float *positions, int32_t *face_sizes, int32_t *face_materials, int32_t *indices, float *uvs, float *normals, float *colors )
{
	const ufbx_mesh *mesh = node_mesh( f, node );
	if ( !mesh ) return;
	for ( size_t i = 0; i < mesh->num_vertices; i++ )
	{
		ufbx_vec3 p = mesh->vertices.data[i];
		positions[i * 3 + 0] = (float)p.x; positions[i * 3 + 1] = (float)p.y; positions[i * 3 + 2] = (float)p.z;
	}

	size_t materials = polygon_material_count( f->nodes[node], mesh );
	size_t face = 0, corner = 0;
	for ( size_t i = 0; i < mesh->faces.count; i++ )
	{
		ufbx_face in = mesh->faces.data[i];
		if ( in.num_indices < 3 ) continue;
		uint32_t material = i < mesh->face_material.count ? mesh->face_material.data[i] : 0;
		face_sizes[face] = (int32_t)in.num_indices;
		face_materials[face] = material < materials ? (int32_t)material : 0;
		face++;
		for ( uint32_t k = 0; k < in.num_indices; k++, corner++ )
		{
			uint32_t ix = in.index_begin + k;
			indices[corner] = (int32_t)mesh->vertex_indices.data[ix];
			if ( uvs && mesh->vertex_uv.exists )
			{
				ufbx_vec2 uv = ufbx_get_vertex_vec2( &mesh->vertex_uv, ix );
				uvs[corner * 2 + 0] = (float)uv.x;
				uvs[corner * 2 + 1] = (float)( 1.0 - uv.y );
			}
			if ( normals && mesh->vertex_normal.exists )
			{
				ufbx_vec3 nn = ufbx_get_vertex_vec3( &mesh->vertex_normal, ix );
				normals[corner * 3 + 0] = (float)nn.x; normals[corner * 3 + 1] = (float)nn.y; normals[corner * 3 + 2] = (float)nn.z;
			}
			if ( colors && mesh->vertex_color.exists )
			{
				ufbx_vec4 col = ufbx_get_vertex_vec4( &mesh->vertex_color, ix );
				colors[corner * 4 + 0] = (float)col.x; colors[corner * 4 + 1] = (float)col.y; colors[corner * 4 + 2] = (float)col.z; colors[corner * 4 + 3] = (float)col.w;
			}
		}
	}
}

// Raised with each export added: the importer refuses an older library rather than fail on a missing export mid-import
FRT_API int32_t frt_assetlib_abi( void ) { return 4; }

FRT_API int32_t frt_fbx_take_count( const frt_fbx *f ) { return (int32_t)f->scene->anim_stacks.count; }
FRT_API const char *frt_fbx_take_name( const frt_fbx *f, int32_t t ) { return f->scene->anim_stacks.data[t]->name.data; }

FRT_API void frt_fbx_take_range( const frt_fbx *f, int32_t t, double *begin, double *end )
{
	*begin = f->scene->anim_stacks.data[t]->time_begin;
	*end = f->scene->anim_stacks.data[t]->time_end;
}

FRT_API int32_t frt_fbx_take_animates( const frt_fbx *f, int32_t t, int32_t node )
{
	const ufbx_anim_stack *stack = f->scene->anim_stacks.data[t];
	const ufbx_element *element = &f->nodes[node]->element;
	for ( size_t l = 0; l < stack->layers.count; l++ )
	{
		const ufbx_anim_layer *layer = stack->layers.data[l];
		for ( size_t p = 0; p < layer->anim_props.count; p++ )
			if ( layer->anim_props.data[p].element == element ) return 1;
	}
	return 0;
}

FRT_API void frt_fbx_sample( const frt_fbx *f, int32_t t, int32_t node, double time, float *out10 )
{
	ufbx_transform x = ufbx_evaluate_transform( f->scene->anim_stacks.data[t]->anim, f->nodes[node], time );
	out10[0] = (float)x.translation.x; out10[1] = (float)x.translation.y; out10[2] = (float)x.translation.z;
	out10[3] = (float)x.rotation.x; out10[4] = (float)x.rotation.y; out10[5] = (float)x.rotation.z; out10[6] = (float)x.rotation.w;
	out10[7] = (float)x.scale.x; out10[8] = (float)x.scale.y; out10[9] = (float)x.scale.z;
}

// A vertex shared by corners whose tangents differ keeps the last one.
typedef struct frt_mikk
{
	const float *positions, *normals, *uvs;
	const int32_t *indices;
	int32_t triangles;
	float *tangents;
} frt_mikk;

static int mikk_faces( const SMikkTSpaceContext *c ) { return ( (frt_mikk *)c->m_pUserData )->triangles; }
static int mikk_face_vertices( const SMikkTSpaceContext *c, const int face ) { (void)c; (void)face; return 3; }
static int mikk_index( const SMikkTSpaceContext *c, int face, int vert ) { return ( (frt_mikk *)c->m_pUserData )->indices[face * 3 + vert]; }

static void mikk_position( const SMikkTSpaceContext *c, float out[], const int face, const int vert )
{
	const float *p = ( (frt_mikk *)c->m_pUserData )->positions + mikk_index( c, face, vert ) * 3;
	out[0] = p[0]; out[1] = p[1]; out[2] = p[2];
}

static void mikk_normal( const SMikkTSpaceContext *c, float out[], const int face, const int vert )
{
	const float *n = ( (frt_mikk *)c->m_pUserData )->normals + mikk_index( c, face, vert ) * 3;
	out[0] = n[0]; out[1] = n[1]; out[2] = n[2];
}

static void mikk_uv( const SMikkTSpaceContext *c, float out[], const int face, const int vert )
{
	const float *t = ( (frt_mikk *)c->m_pUserData )->uvs + mikk_index( c, face, vert ) * 2;
	out[0] = t[0]; out[1] = t[1];
}

static void mikk_set( const SMikkTSpaceContext *c, const float tangent[], const float sign, const int face, const int vert )
{
	float *t = ( (frt_mikk *)c->m_pUserData )->tangents + mikk_index( c, face, vert ) * 4;
	t[0] = tangent[0]; t[1] = tangent[1]; t[2] = tangent[2]; t[3] = sign;
}

FRT_API int32_t frt_tangents( const float *positions, const float *normals, const float *uvs, const int32_t *indices, int32_t index_count, float *tangents )
{
	frt_mikk data = { positions, normals, uvs, indices, index_count / 3, tangents };
	SMikkTSpaceInterface iface;
	memset( &iface, 0, sizeof( iface ) );
	iface.m_getNumFaces = mikk_faces;
	iface.m_getNumVerticesOfFace = mikk_face_vertices;
	iface.m_getPosition = mikk_position;
	iface.m_getNormal = mikk_normal;
	iface.m_getTexCoord = mikk_uv;
	iface.m_setTSpaceBasic = mikk_set;
	SMikkTSpaceContext context = { &iface, &data };
	return genTangSpaceDefault( &context ) ? 1 : 0;
}
