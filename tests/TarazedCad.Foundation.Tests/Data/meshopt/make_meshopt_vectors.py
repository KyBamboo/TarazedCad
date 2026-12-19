"""Regenerates vectors.bin.gz, the byte-exact test vectors for TarazedCad.Compression.MeshoptDecoder.

Builds a small C++ program against the reference meshoptimizer library, which encodes synthetic vertex, index and
filter data and records the reference decoder's output (filters use its scalar code path, -DMESHOPTIMIZER_NO_SIMD,
compiled without FMA contraction). The same program built with SIMD is run as a cross-check.

Usage: python3 make_meshopt_vectors.py [path/to/meshoptimizer]   (default: clones the pinned commit; needs git, g++)

File format (little-endian), gzip-compressed:
  "MOPTVEC1", u32 caseCount, cases, u32 blobCount, blobs (u32 length + bytes)
  case: str name, str mode, str filter, i32 count, i32 stride, i32 inputBlob, i32 expectedBlob, i32 expectedLength
        (str = u16 length + ASCII). mode is ATTRIBUTES/TRIANGLES/INDICES (decode the stream) or FILTER (apply the
        filter to the input in place). expectedBlob -1 means the reference rejects the input; otherwise the expected
        output is the first expectedLength bytes of that blob.
"""
import gzip, os, shutil, subprocess, sys, tempfile

COMMIT = "f0a684f11ead064e176775c9b796f82a55910e92"  # meshoptimizer 1.3
here = os.path.dirname(os.path.abspath(__file__))

GEN_CPP = r"""
#include "meshoptimizer.h"
#include <assert.h>
#include <math.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <map>
#include <string>
#include <vector>

typedef std::vector<unsigned char> Bytes;

struct Case { std::string name, mode, filter; int count, stride, input, expected, expectedLength; };
static std::vector<Case> cases;
static std::vector<Bytes> blobs;
static std::map<Bytes, int> blobIndex;
static int mismatches = 0;

static int blob(const Bytes& b)
{
	std::map<Bytes, int>::iterator it = blobIndex.find(b);
	if (it != blobIndex.end()) return it->second;
	blobs.push_back(b);
	return blobIndex[b] = int(blobs.size() - 1);
}

static void add(const std::string& name, const char* mode, const char* filter, size_t count, size_t stride, const Bytes& input, int expected, size_t expectedLength)
{
	Case c = {name, mode, filter, int(count), int(stride), blob(input), expected, int(expectedLength)};
	cases.push_back(c);
}

static unsigned int rngState = 1;
static unsigned int rnd() { rngState ^= rngState << 13; rngState ^= rngState >> 17; rngState ^= rngState << 5; return rngState; }
static float rndf() { return float(rnd() >> 8) / float(1 << 24); } // [0, 1)

static void put32(unsigned char* p, unsigned int v) { memcpy(p, &v, 4); }
static void putf(unsigned char* p, float f) { memcpy(p, &f, 4); }

// ---------------------------------------------------------------- vertex data
// Mixed content: each 4-byte channel gets a kind (smooth floats, smooth 16-bit pairs, 8-bit normals, constants,
// noise, counters, sparse bytes) that changes for part of the stream, so every control mode, bit width and channel
// mode of the codec gets exercised.
static Bytes mixedVertices(size_t count, size_t stride, unsigned int seed)
{
	rngState = seed;
	Bytes v(count * stride);
	for (size_t i = 0; i < count; ++i)
		for (size_t c = 0; c < stride / 4; ++c)
		{
			unsigned char* p = &v[i * stride + c * 4];
			int kind = int((c + seed) % 7);
			if (i >= 600 && i < 800) kind = (kind + 3) % 7;
			float t = float(i);
			switch (kind)
			{
			case 0: putf(p, floorf((sinf(t * 0.05f + float(c)) * 10.f + float(c)) * 1024.f) / 1024.f); break;
			case 1:
			{
				unsigned short a = (unsigned short)(32768 + 20000 * sinf(t * 0.01f * float(c + 1)));
				unsigned short b = (unsigned short)(i * 7 + c * 100);
				memcpy(p, &a, 2), memcpy(p + 2, &b, 2);
				break;
			}
			case 2:
				for (int k = 0; k < 4; ++k) p[k] = (unsigned char)(signed char)(127.f * sinf(t * 0.1f + float(c + k)));
				break;
			case 3: putf(p, 1.f); break;
			case 4: put32(p, 0x3c000000u | (rnd() & 0xffff)); break; // noise in the low half: literal bytes
			case 5: put32(p, unsigned(i * 3 + c)); break;
			default:
				for (int k = 0; k < 4; ++k) p[k] = (rnd() % 23 == 0) ? (unsigned char)rnd() : 0;
				break;
			}
		}
	return v;
}

// Interleaved mesh vertex: float3 position on a sphere, int8x4 normal, unorm16x2 uv (20 bytes) or float normal+uv (32).
static Bytes meshVertices(size_t count, size_t stride)
{
	Bytes v(count * stride);
	for (size_t i = 0; i < count; ++i)
	{
		unsigned char* p = &v[i * stride];
		float u = float(i % 40) / 39.f, w = float(i / 40) / 39.f;
		float th = u * 6.2831853f, ph = w * 3.1415926f;
		float n[3] = {sinf(ph) * cosf(th), sinf(ph) * sinf(th), cosf(ph)};
		for (int k = 0; k < 3; ++k) putf(p + k * 4, n[k] * 2.5f);
		if (stride == 20)
		{
			for (int k = 0; k < 3; ++k) p[12 + k] = (unsigned char)(signed char)meshopt_quantizeSnorm(n[k], 8);
			p[15] = 0;
			unsigned short uu = (unsigned short)meshopt_quantizeUnorm(u, 16), ww = (unsigned short)meshopt_quantizeUnorm(w, 16);
			memcpy(p + 16, &uu, 2), memcpy(p + 18, &ww, 2);
		}
		else
		{
			for (int k = 0; k < 3; ++k) putf(p + 12 + k * 4, n[k]);
			putf(p + 24, u), putf(p + 28, w);
		}
	}
	return v;
}

static Bytes encodeVertex(const Bytes& data, size_t count, size_t stride, int level, int version)
{
	Bytes enc(meshopt_encodeVertexBufferBound(count, stride));
	enc.resize(meshopt_encodeVertexBufferLevel(&enc[0], enc.size(), count ? &data[0] : NULL, count, stride, level, version));
	assert(!enc.empty());
	return enc;
}

static void checkVertexDecode(const Bytes& enc, size_t count, size_t stride, const unsigned char* expected, const char* name)
{
	Bytes out(count * stride + 1);
	int rc = meshopt_decodeVertexBuffer(&out[0], count, stride, &enc[0], enc.size());
	if (rc != 0 || (count && memcmp(&out[0], expected, count * stride) != 0)) { fprintf(stderr, "reference vertex decode mismatch: %s\n", name); mismatches++; }
}

static void vertexCase(const char* dataset, const Bytes& source, size_t count, size_t stride, int version, int level)
{
	Bytes enc = encodeVertex(source, count, stride, level, version);
	char name[128];
	snprintf(name, sizeof(name), "attr/%s/s%d/n%d/v%d%s", dataset, int(stride), int(count), version, version ? (std::string("L") + char('0' + level)).c_str() : "");
	checkVertexDecode(enc, count, stride, &source[0], name);
	add(name, "ATTRIBUTES", "NONE", count, stride, enc, blob(source), count * stride);
}

// Walks an encoded attribute stream to report which codec features it uses.
static long cover[64];
enum { CV0Bits = 0, CV1Ctrl0Bits = 4, CV1Ctrl1Bits = 8, CCtrl = 12, CChan = 16, CRot = 20 };
static void coverVertex(const Bytes& enc, size_t count, size_t stride)
{
	int version = enc[0] & 15;
	size_t tail = stride + (version ? stride / 4 : 0);
	const unsigned char* channels = &enc[enc.size() - tail + stride];
	if (version)
		for (size_t k = 0; k < stride / 4; ++k) { cover[CChan + (channels[k] & 3)]++; if ((channels[k] & 3) == 2 && (channels[k] >> 4)) cover[CRot]++; }
	size_t bs = ((8192 / stride) & ~15) < 256 ? ((8192 / stride) & ~15) : 256;
	const unsigned char* d = &enc[1];
	static const int b0[4] = {0, 2, 4, 8}, b1[5] = {0, 1, 2, 4, 8};
	for (size_t off = 0; off < count; off += bs)
	{
		size_t n = count - off < bs ? count - off : bs, al = (n + 15) & ~size_t(15);
		const unsigned char* ctrl = d;
		if (version) d += stride / 4;
		for (size_t k = 0; k < stride; ++k)
		{
			int c = version ? (ctrl[k / 4] >> ((k % 4) * 2)) & 3 : 0;
			if (version) cover[CCtrl + c]++;
			if (c == 3) { d += n; continue; }
			if (c == 2) continue;
			const unsigned char* hdr = d;
			d += (al / 16 + 3) / 4;
			for (size_t g = 0; g < al / 16; ++g)
			{
				int hk = (hdr[g / 4] >> ((g % 4) * 2)) & 3;
				int bits = version ? b1[hk + c] : b0[hk];
				cover[(version == 0 ? CV0Bits : c == 0 ? CV1Ctrl0Bits : CV1Ctrl1Bits) + hk]++;
				if (bits == 0) continue;
				if (bits == 8) { d += 16; continue; }
				int sent = (1 << bits) - 1, extra = 0;
				for (int e = 0; e < 16; ++e)
				{
					int bitpos = e * bits;
					int byte = d[bitpos / 8];
					int val = bits == 1 ? (byte >> (bitpos % 8)) & 1 : (byte >> (8 - bits - bitpos % 8)) & sent;
					extra += val == sent;
				}
				d += 2 * bits + extra;
			}
		}
	}
}

// ---------------------------------------------------------------- index data
static std::vector<unsigned int> gridIndices(unsigned int w, unsigned int h)
{
	std::vector<unsigned int> ib;
	for (unsigned int y = 0; y + 1 < h; ++y)
		for (unsigned int x = 0; x + 1 < w; ++x)
		{
			unsigned int a = y * w + x, b = a + 1, c = a + w, d = c + 1;
			unsigned int q[6] = {a, b, d, a, d, c};
			ib.insert(ib.end(), q, q + 6);
		}
	return ib;
}

static std::vector<unsigned int> optimizedGrid(unsigned int w, unsigned int h)
{
	std::vector<unsigned int> ib = gridIndices(w, h);
	meshopt_optimizeVertexCache(&ib[0], &ib[0], ib.size(), w * h);
	std::vector<unsigned int> remap(w * h);
	meshopt_optimizeVertexFetchRemap(&remap[0], &ib[0], ib.size(), w * h);
	meshopt_remapIndexBuffer(&ib[0], &ib[0], ib.size(), &remap[0]);
	return ib;
}

static Bytes indexBytes(const std::vector<unsigned int>& ib, int size)
{
	Bytes b(ib.size() * size);
	for (size_t i = 0; i < ib.size(); ++i)
	{
		if (size == 2) { unsigned short s = (unsigned short)ib[i]; memcpy(&b[i * 2], &s, 2); }
		else memcpy(&b[i * 4], &ib[i], 4);
	}
	return b;
}

static size_t maxVertex(const std::vector<unsigned int>& ib)
{
	size_t m = 0;
	for (size_t i = 0; i < ib.size(); ++i) m = ib[i] + size_t(1) > m ? ib[i] + size_t(1) : m;
	return m;
}

static long codeCover[8]; // edge+next, edge+fifo, edge+last-1/+1, edge+free, table, 0xfe, 0xff, reset
static void coverTriangles(const Bytes& enc, size_t count)
{
	for (size_t i = 0; i < count / 3; ++i)
	{
		int c = enc[1 + i], fec = c & 15;
		if (c < 0xf0) codeCover[fec == 0 ? 0 : fec == 15 ? 3 : (fec >= 13 && (enc[0] & 15)) ? 2 : 1]++;
		else codeCover[c < 0xfe ? 4 : c == 0xfe ? 5 : 6]++;
	}
}

static Bytes encodeTriangles(const std::vector<unsigned int>& ib, int version)
{
	meshopt_encodeIndexVersion(version);
	Bytes enc(meshopt_encodeIndexBufferBound(ib.size(), maxVertex(ib)));
	enc.resize(meshopt_encodeIndexBuffer(&enc[0], enc.size(), ib.empty() ? NULL : &ib[0], ib.size()));
	assert(!enc.empty());
	return enc;
}

static bool sameTriangle(const unsigned int* a, const unsigned int* b)
{
	for (int r = 0; r < 3; ++r)
		if (a[0] == b[r] && a[1] == b[(r + 1) % 3] && a[2] == b[(r + 2) % 3]) return true;
	return false;
}

// The codec keeps triangle order and winding but may rotate each triangle's indices, so the reference decoder's
// output (checked to be such a rotation of the input) is the expected result.
static void triangleCase(const char* dataset, const std::vector<unsigned int>& ib, int version)
{
	Bytes enc = encodeTriangles(ib, version);
	coverTriangles(enc, ib.size());
	std::vector<unsigned int> dec(ib.size() + 1);
	if (meshopt_decodeIndexBuffer(&dec[0], ib.size(), 4, &enc[0], enc.size()) != 0) { fprintf(stderr, "reference index decode failed: %s\n", dataset); mismatches++; }
	for (size_t i = 0; i < ib.size(); i += 3)
		if (!sameTriangle(&ib[i], &dec[i])) { fprintf(stderr, "reference index decode mismatch: %s\n", dataset); mismatches++; break; }
	dec.resize(ib.size());
	for (int size = 2; size <= 4; size += 2)
	{
		Bytes expected = indexBytes(dec, size), out(expected.size() + 4);
		if (meshopt_decodeIndexBuffer(&out[0], ib.size(), size, &enc[0], enc.size()) != 0 || (!ib.empty() && memcmp(&out[0], &expected[0], expected.size()) != 0))
			{ fprintf(stderr, "reference index decode mismatch: %s/%d\n", dataset, size); mismatches++; }
		char name[128];
		snprintf(name, sizeof(name), "tri/%s/n%d/v%d/i%d", dataset, int(ib.size()), version, size * 8);
		add(name, "TRIANGLES", "NONE", ib.size(), size, enc, blob(expected), expected.size());
	}
}

static Bytes encodeSequence(const std::vector<unsigned int>& ib, int version)
{
	meshopt_encodeIndexVersion(version);
	Bytes enc(meshopt_encodeIndexSequenceBound(ib.size(), maxVertex(ib)));
	enc.resize(meshopt_encodeIndexSequence(&enc[0], enc.size(), ib.empty() ? NULL : &ib[0], ib.size()));
	assert(!enc.empty());
	return enc;
}

static void sequenceCase(const char* dataset, const std::vector<unsigned int>& ib, int version)
{
	Bytes enc = encodeSequence(ib, version);
	for (int size = 2; size <= 4; size += 2)
	{
		Bytes expected = indexBytes(ib, size), out(expected.size() + 4);
		if (meshopt_decodeIndexSequence(&out[0], ib.size(), size, &enc[0], enc.size()) != 0 || (!ib.empty() && memcmp(&out[0], &expected[0], expected.size()) != 0))
			{ fprintf(stderr, "reference sequence decode mismatch: %s\n", dataset); mismatches++; }
		char name[128];
		snprintf(name, sizeof(name), "seq/%s/n%d/v%d/i%d", dataset, int(ib.size()), version, size * 8);
		add(name, "INDICES", "NONE", ib.size(), size, enc, blob(expected), expected.size());
	}
}

// ---------------------------------------------------------------- filters
static void randomUnit(float* v, int n)
{
	float l = 0;
	do
	{
		l = 0;
		for (int k = 0; k < n; ++k) v[k] = rndf() * 2 - 1, l += v[k] * v[k];
	} while (l < 0.01f || l > 1);
	for (int k = 0; k < n; ++k) v[k] /= sqrtf(l);
}

static void filterCase(const std::string& name, const char* filter, const Bytes& input, size_t count, size_t stride, bool gltf)
{
	Bytes out = input;
	if (!strcmp(filter, "OCTAHEDRAL")) meshopt_decodeFilterOct(&out[0], count, stride);
	else if (!strcmp(filter, "QUATERNION")) meshopt_decodeFilterQuat(&out[0], count, stride);
	else if (!strcmp(filter, "EXPONENTIAL")) meshopt_decodeFilterExp(&out[0], count, stride);
	else meshopt_decodeFilterColor(&out[0], count, stride);
	add(name, "FILTER", filter, count, stride, input, blob(out), out.size());

	// the same data through the glTF path: attribute codec v1 + filter
	if (!gltf) return;
	Bytes enc = encodeVertex(input, count, stride, 2, 1);
	add("gltf/" + name, "ATTRIBUTES", filter, count, stride, enc, blob(out), out.size());
}

static void filters()
{
	const size_t n = 64;
	char name[128];

	// octahedral: encoder output for random unit vectors (w = random), plus raw inputs incl. a degenerate zero vector
	for (int stride = 4; stride <= 8; stride += 4)
	{
		static const int bits8[] = {4, 6, 8}, bits16[] = {9, 12, 16};
		for (int b = 0; b < 3; ++b)
		{
			int bits = stride == 4 ? bits8[b] : bits16[b];
			rngState = 100 + bits;
			std::vector<float> data(n * 4);
			for (size_t i = 0; i < n; ++i) randomUnit(&data[i * 4], 3), data[i * 4 + 3] = rndf() * 2 - 1;
			float axes[6][3] = {{1, 0, 0}, {-1, 0, 0}, {0, 1, 0}, {0, -1, 0}, {0, 0, 1}, {0, 0, -1}};
			for (int a = 0; a < 6; ++a) memcpy(&data[a * 4], axes[a], 12);
			Bytes enc(n * stride);
			meshopt_encodeFilterOct(&enc[0], n, stride, bits, &data[0]);
			snprintf(name, sizeof(name), "oct/s%d/k%d", stride, bits);
			filterCase(name, "OCTAHEDRAL", enc, n, stride, b == 2);
		}
		rngState = 7 + stride;
		Bytes raw(n * stride);
		int one = stride == 4 ? 127 : 32767;
		for (size_t i = 0; i < n; ++i)
		{
			int c[4] = {int(rnd() % (2 * one + 1)) - one, int(rnd() % (2 * one + 1)) - one, one, int(rnd() & (stride == 4 ? 0xff : 0xffff))};
			if (i == 0) c[0] = c[1] = c[2] = 0;
			for (int k = 0; k < 4; ++k)
			{
				if (stride == 4) raw[i * 4 + k] = (unsigned char)c[k];
				else { short s = short(c[k]); memcpy(&raw[i * 8 + k * 2], &s, 2); }
			}
		}
		snprintf(name, sizeof(name), "oct/s%d/raw", stride);
		filterCase(name, "OCTAHEDRAL", raw, n, stride, false);
	}

	// quaternion: encoder output at several precisions, plus raw inputs with arbitrary scale/index bits
	static const int qbits[] = {4, 8, 12, 16};
	for (int b = 0; b < 4; ++b)
	{
		rngState = 200 + qbits[b];
		std::vector<float> data(n * 4);
		for (size_t i = 0; i < n; ++i) randomUnit(&data[i * 4], 4);
		Bytes enc(n * 8);
		meshopt_encodeFilterQuat(&enc[0], n, 8, qbits[b], &data[0]);
		snprintf(name, sizeof(name), "quat/s8/k%d", qbits[b]);
		filterCase(name, "QUATERNION", enc, n, 8, b == 3);
	}
	{
		rngState = 300;
		Bytes raw(n * 8);
		for (size_t i = 0; i < n; ++i)
			for (int k = 0; k < 4; ++k) { short s = short(rnd()); memcpy(&raw[i * 8 + k * 2], &s, 2); }
		filterCase("quat/s8/raw", "QUATERNION", raw, n, 8, false);
	}

	// exponential: all four encoder modes at several mantissa widths, plus raw exponents incl. the edge values
	static const int ebits[] = {8, 15, 23, 24};
	static const int estrides[] = {4, 12, 16};
	static const char* modes[] = {"separate", "sharedvector", "sharedcomponent", "clamped"};
	for (int s = 0; s < 3; ++s)
		for (int m = 0; m < 4; ++m)
			for (int b = 0; b < 4; ++b)
			{
				if ((m + b + s) % 2) continue; // half the grid keeps the file small while every mode/bits/stride appears
				int stride = estrides[s];
				rngState = 400 + stride * 16 + m * 4 + b;
				std::vector<float> data(n * stride / 4);
				for (size_t i = 0; i < data.size(); ++i)
				{
					float mag = powf(2.f, float(int(rnd() % 60) - 30));
					data[i] = (rndf() * 2 - 1) * mag;
					if (i % 17 == 0) data[i] = 0;
				}
				Bytes enc(n * stride);
				meshopt_encodeFilterExp(&enc[0], n, stride, ebits[b], &data[0], meshopt_EncodeExpMode(m));
				snprintf(name, sizeof(name), "exp/s%d/k%d/%s", stride, ebits[b], modes[m]);
				filterCase(name, "EXPONENTIAL", enc, n, stride, m == 0 && b == 2);
			}
	{
		rngState = 500;
		Bytes raw(n * 8);
		static const int edge[] = {-128, -127, -126, -100, 0, 100, 126, 127};
		for (size_t i = 0; i < n * 2; ++i)
		{
			int e = i < 16 ? edge[i % 8] : int(rnd() % 201) - 100;
			unsigned int m = rnd() & 0xffffff;
			if (e == -128 && (m & 0xffffff) == 0) m = 1; // -inf * 0 is a platform-specific NaN
			put32(&raw[i * 4], (m & 0xffffff) | (unsigned(e) << 24));
		}
		filterCase("exp/s8/raw", "EXPONENTIAL", raw, n, 8, false);
	}

	// colour: encoder output for random colours, plus raw inputs incl. zero alpha (no scale bit)
	for (int stride = 4; stride <= 8; stride += 4)
	{
		static const int cbits8[] = {3, 6, 8}, cbits16[] = {10, 12, 16};
		for (int b = 0; b < 3; ++b)
		{
			int bits = stride == 4 ? cbits8[b] : cbits16[b];
			rngState = 600 + bits;
			std::vector<float> data(n * 4);
			for (size_t i = 0; i < data.size(); ++i) data[i] = rndf();
			for (int k = 0; k < 4; ++k) data[k] = 0, data[4 + k] = 1; // black/transparent, white/opaque
			Bytes enc(n * stride);
			meshopt_encodeFilterColor(&enc[0], n, stride, bits, &data[0]);
			snprintf(name, sizeof(name), "color/s%d/k%d", stride, bits);
			filterCase(name, "COLOR", enc, n, stride, b == 2);
		}
		rngState = 700 + stride;
		Bytes raw(n * stride);
		for (size_t i = 0; i < raw.size(); ++i) raw[i] = (unsigned char)rnd();
		raw[stride - 1] = 0;
		if (stride == 8) raw[stride - 2] = 0;
		snprintf(name, sizeof(name), "color/s%d/raw", stride);
		filterCase(name, "COLOR", raw, n, stride, false);
	}
}

// ---------------------------------------------------------------- malformed and mutated streams
// The reference's accept/reject decision (and output when it accepts) for corrupted streams.
static void mutate(Bytes& b)
{
	int op = int(rnd() % 4);
	size_t pos = rnd() % b.size();
	if (op == 0) b[pos] ^= (unsigned char)(1 << (rnd() % 8));
	else if (op == 1) b[pos] = (unsigned char)rnd();
	else if (op == 2) b.resize(pos ? pos : 1);
	else b.insert(b.begin() + pos, (unsigned char)rnd());
}

static void fuzz()
{
	rngState = 12345;
	char name[128];
	for (int t = 0; t < 120; ++t)
	{
		size_t stride = 4 * (1 + rnd() % 6), count = 1 + rnd() % 40;
		Bytes src = mixedVertices(count, stride, 900 + t);
		Bytes enc = encodeVertex(src, count, stride, int(rnd() % 4), int(rnd() % 2));
		int muts = 1 + int(rnd() % 3);
		for (int m = 0; m < muts; ++m) mutate(enc);
		Bytes out(count * stride);
		int rc = meshopt_decodeVertexBuffer(&out[0], count, stride, &enc[0], enc.size());
		snprintf(name, sizeof(name), "fuzz/attr/%d", t);
		add(name, "ATTRIBUTES", "NONE", count, stride, enc, rc == 0 ? blob(out) : -1, rc == 0 ? out.size() : 0);
	}
	for (int t = 0; t < 80; ++t)
	{
		unsigned int gw = 3 + rnd() % 5, gh = 3 + rnd() % 5;
		std::vector<unsigned int> ib = gridIndices(gw, gh);
		for (size_t i = 0; i < ib.size(); i += 7) ib[i] = rnd() % 300;
		bool seq = t % 2 == 1;
		Bytes enc = seq ? encodeSequence(ib, 1) : encodeTriangles(ib, int(rnd() % 2));
		int muts = 1 + int(rnd() % 3);
		for (int m = 0; m < muts; ++m) mutate(enc);
		Bytes out(ib.size() * 4);
		int rc = seq ? meshopt_decodeIndexSequence(&out[0], ib.size(), 4, &enc[0], enc.size()) : meshopt_decodeIndexBuffer(&out[0], ib.size(), 4, &enc[0], enc.size());
		snprintf(name, sizeof(name), "fuzz/%s/%d", seq ? "seq" : "tri", t);
		add(name, seq ? "INDICES" : "TRIANGLES", "NONE", ib.size(), 4, enc, rc == 0 ? blob(out) : -1, rc == 0 ? out.size() : 0);
	}
}

static void writeStr(FILE* f, const std::string& s)
{
	unsigned short n = (unsigned short)s.size();
	fwrite(&n, 2, 1, f);
	fwrite(s.data(), 1, s.size(), f);
}

int main(int argc, char** argv)
{
	// attribute codec: strides 4..64 and the maximum, counts on and off the 16-element group and 256-element block grid
	static const int strides[] = {4, 8, 12, 16, 20, 24, 32, 48, 64};
	static const int counts[] = {1, 15, 16, 17, 256, 1000};
	for (int s = 0; s < 9; ++s)
	{
		int stride = strides[s];
		bool large = stride == 4 || stride == 64; // 4 and 8 blocks, partial last block
		Bytes source = mixedVertices(large ? 1000 : 256, stride, stride);
		for (int c = 0; c < 6; ++c)
		{
			int count = counts[c];
			if (count == 1000 && !large) continue;
			vertexCase("mixed", source, count, stride, 0, 0);
			// level 3 (xor channels) and the default level 2 everywhere; levels 0/1 (no channel modes, cheaper control
			// selection) at a count off the group grid, and at a full block for two strides
			for (int level = 0; level <= 3; ++level)
				if (level >= 2 || count == 17 || (count == 256 && (stride == 12 || stride == 32)))
					vertexCase("mixed", source, count, stride, 1, level);
		}
	}
	{
		Bytes big = mixedVertices(64, 256, 3);
		static const int bc[] = {1, 31, 32, 33, 64};
		for (int c = 0; c < 5; ++c) for (int v = 0; v <= 1; ++v) vertexCase("mixed", big, bc[c], 256, v, 3);
		Bytes zeros(1000 * 16);
		Bytes noise(100 * 36);
		rngState = 77;
		for (size_t i = 0; i < noise.size(); ++i) noise[i] = (unsigned char)rnd();
		for (int v = 0; v <= 1; ++v)
		{
			vertexCase("zeros", zeros, 1000, 16, v, 2);
			vertexCase("noise", noise, 100, 36, v, 2);
			vertexCase("mesh", meshVertices(256, 20), 256, 20, v, 3);
			vertexCase("mesh", meshVertices(256, 32), 256, 32, v, 3);
		}
		rngState = 99;
		Bytes xr(1000 * 16);
		static const int shifts[4] = {6, 13, 22, 29};
		for (size_t i = 0; i < 1000; ++i)
			for (int c = 0; c < 4; ++c) put32(&xr[i * 16 + c * 4], 0x40490fdbu ^ ((rnd() & 15u) << shifts[c]) ^ (c == 3 ? (rnd() & 7u) : 0));
		vertexCase("xorrot", xr, 1000, 16, 1, 3);
		vertexCase("empty", zeros, 0, 16, 0, 2);
		vertexCase("empty", zeros, 0, 16, 1, 2);
	}

	// triangle index codec, versions 0 and 1
	{
		std::vector<unsigned int> grid = optimizedGrid(16, 16);
		std::vector<unsigned int> twice = grid; // second copy restarts at 0 -> reset code in v1
		twice.insert(twice.end(), grid.begin(), grid.end());
		std::vector<unsigned int> large = grid; // 32-bit indices (16-bit decode truncates)
		for (size_t i = 0; i < large.size(); ++i) large[i] += 70000 + unsigned(i % 3) * 1000;
		rngState = 31;
		std::vector<unsigned int> soup(600);
		for (size_t i = 0; i < soup.size(); ++i) soup[i] = rnd() % 5000;
		std::vector<unsigned int> strip; // strip-like triangle list: last+1 / last-1 codes
		for (unsigned int i = 0; i < 300; ++i) { unsigned int t[3] = {i, i + 1, i + 2}; strip.insert(strip.end(), t, t + 3); }
		for (unsigned int i = 0; i < 100; ++i) { unsigned int t[3] = {1000 - i, 999 - i, 2000 + i * 3}; strip.insert(strip.end(), t, t + 3); }
		std::vector<unsigned int> one(3), none;
		one[0] = 5, one[1] = 9, one[2] = 2;
		for (int v = 0; v <= 1; ++v)
		{
			triangleCase("grid", grid, v);
			triangleCase("twice", twice, v);
			triangleCase("large", large, v);
			triangleCase("soup", soup, v);
			triangleCase("strip", strip, v);
			triangleCase("one", one, v);
			triangleCase("empty", none, v);
		}
	}

	// index sequence codec
	{
		std::vector<unsigned int> grid = optimizedGrid(16, 16), lines;
		for (size_t i = 0; i < grid.size(); i += 3) { unsigned int l[4] = {grid[i], grid[i + 1], grid[i + 1], grid[i + 2]}; lines.insert(lines.end(), l, l + 4); }
		std::vector<unsigned int> strip(grid.size() / 3 * 5 + 64);
		strip.resize(meshopt_stripify(&strip[0], &grid[0], grid.size(), 256, ~0u)); // ~0u restarts: huge deltas
		rngState = 41;
		std::vector<unsigned int> wide(300), bimodal;
		for (size_t i = 0; i < wide.size(); ++i) wide[i] = 0xc0000000u + rnd() % (1u << 29); // > 2^31, deltas within +-2^30
		for (unsigned int i = 0; i < 300; ++i) bimodal.push_back(i % 2 ? 50000 - i * 3 : i * 2);
		std::vector<unsigned int> one(1, 123456), none;
		sequenceCase("lines", lines, 1);
		sequenceCase("strip", strip, 1);
		sequenceCase("wide", wide, 1);
		sequenceCase("bimodal", bimodal, 1);
		sequenceCase("bimodal", bimodal, 0);
		sequenceCase("one", one, 1);
		sequenceCase("empty", none, 1);
	}

	filters();
	fuzz();

	FILE* f = fopen(argv[1], "wb");
	fwrite("MOPTVEC1", 1, 8, f);
	unsigned int n = unsigned(cases.size());
	fwrite(&n, 4, 1, f);
	for (size_t i = 0; i < cases.size(); ++i)
	{
		const Case& c = cases[i];
		writeStr(f, c.name), writeStr(f, c.mode), writeStr(f, c.filter);
		int v[5] = {c.count, c.stride, c.input, c.expected, c.expectedLength};
		fwrite(v, 4, 5, f);
	}
	n = unsigned(blobs.size());
	fwrite(&n, 4, 1, f);
	for (size_t i = 0; i < blobs.size(); ++i)
	{
		unsigned int len = unsigned(blobs[i].size());
		fwrite(&len, 4, 1, f);
		if (len) fwrite(&blobs[i][0], 1, len, f);
	}
	fclose(f);

	// coverage report
	for (size_t i = 0; i < cases.size(); ++i)
		if (cases[i].mode == "ATTRIBUTES" && cases[i].name.compare(0, 5, "fuzz/") != 0)
			coverVertex(blobs[cases[i].input], cases[i].count, cases[i].stride);
	fprintf(stderr, "cases %d, blobs %d, reference mismatches %d\n", int(cases.size()), int(blobs.size()), mismatches);
	fprintf(stderr, "v0 group modes      %ld %ld %ld %ld\n", cover[0], cover[1], cover[2], cover[3]);
	fprintf(stderr, "v1 ctrl0 group modes %ld %ld %ld %ld\n", cover[4], cover[5], cover[6], cover[7]);
	fprintf(stderr, "v1 ctrl1 group modes %ld %ld %ld %ld\n", cover[8], cover[9], cover[10], cover[11]);
	fprintf(stderr, "v1 control modes    %ld %ld %ld %ld\n", cover[12], cover[13], cover[14], cover[15]);
	fprintf(stderr, "v1 channel modes    %ld %ld %ld (rotated xor %ld)\n", cover[16], cover[17], cover[18], cover[20]);
	fprintf(stderr, "triangle codes: next %ld fifo %ld last+-1 %ld free %ld table %ld fe %ld ff %ld\n",
	    codeCover[0], codeCover[1], codeCover[2], codeCover[3], codeCover[4], codeCover[5], codeCover[6]);
	return mismatches ? 1 : 0;
}
"""


def build(src, work, name, flags):
    exe = os.path.join(work, name)
    sources = [os.path.join(src, "src", f) for f in sorted(os.listdir(os.path.join(src, "src"))) if f.endswith(".cpp")]
    subprocess.check_call(["g++", "-O2", "-ffp-contract=off", "-I", os.path.join(src, "src"), *flags,
                           os.path.join(work, "gen.cpp"), *sources, "-o", exe])
    return exe


def main():
    work = tempfile.mkdtemp(prefix="meshopt-vectors-")
    try:
        src = sys.argv[1] if len(sys.argv) > 1 else os.path.join(work, "meshoptimizer")
        if len(sys.argv) <= 1:
            subprocess.check_call(["git", "clone", "-q", "https://github.com/zeux/meshoptimizer", src])
            subprocess.check_call(["git", "-C", src, "checkout", "-q", COMMIT])
        with open(os.path.join(work, "gen.cpp"), "w") as f:
            f.write(GEN_CPP)
        scalar = build(src, work, "gen_scalar", ["-DMESHOPTIMIZER_NO_SIMD"])
        simd = build(src, work, "gen_simd", ["-mssse3", "-mpopcnt"])
        subprocess.check_call([scalar, os.path.join(work, "scalar.bin")])
        subprocess.check_call([simd, os.path.join(work, "simd.bin")])
        report_simd_differences(os.path.join(work, "scalar.bin"), os.path.join(work, "simd.bin"))
        with open(os.path.join(work, "scalar.bin"), "rb") as f:
            raw = f.read()
        with open(os.path.join(here, "vectors.bin.gz"), "wb") as f:
            f.write(gzip.compress(raw, 9, mtime=0))
        print(f"vectors.bin.gz: {len(raw)} bytes raw, {os.path.getsize(os.path.join(here, 'vectors.bin.gz'))} compressed")
    finally:
        shutil.rmtree(work, ignore_errors=True)


def read_vectors(path):
    import struct
    with open(path, "rb") as f:
        b = f.read()
    assert b[:8] == b"MOPTVEC1"
    p = 8
    def u32():
        nonlocal p
        v = struct.unpack_from("<I", b, p)[0]; p += 4; return v
    def s():
        nonlocal p
        n = struct.unpack_from("<H", b, p)[0]; p += 2; v = b[p:p + n].decode(); p += n; return v
    cases = []
    for _ in range(u32()):
        name, mode, filt = s(), s(), s()
        vals = struct.unpack_from("<5i", b, p); p += 20
        cases.append((name, mode, filt) + vals)
    blobs = []
    for _ in range(u32()):
        n = u32(); blobs.append(b[p:p + n]); p += n
    return cases, blobs


def report_simd_differences(scalar_path, simd_path):
    """The SIMD filters may round differently (the spec allows 1 ULP); everything else must be identical."""
    import struct
    sc, sb = read_vectors(scalar_path)
    vc, vb = read_vectors(simd_path)
    assert len(sc) == len(vc)
    worst = {}
    for a, b in zip(sc, vc):
        assert a[:6] == b[:6], a[0]
        if (a[6] < 0) != (b[6] < 0):
            raise SystemExit(f"scalar and SIMD reference disagree on accepting {a[0]}")
        if a[6] < 0:
            continue
        ea, eb = sb[a[6]][:a[7]], vb[b[6]][:b[7]]
        if ea == eb:
            continue
        if a[2] == "NONE":
            raise SystemExit(f"scalar and SIMD reference differ on {a[0]}")
        fmt = {"OCTAHEDRAL": "b" if a[4] == 4 else "h", "QUATERNION": "h", "COLOR": "B" if a[4] == 4 else "H", "EXPONENTIAL": "f"}[a[2]]
        n = len(ea) // struct.calcsize(fmt)
        xa, xb = struct.unpack(f"<{n}{fmt}", ea), struct.unpack(f"<{n}{fmt}", eb)
        d = max(abs(x - y) for x, y in zip(xa, xb))
        worst[a[0]] = (d, sum(x != y for x, y in zip(xa, xb)), n)
    for k, (d, cnt, n) in sorted(worst.items()):
        print(f"  SIMD filter differs from scalar: {k}: {cnt}/{n} components, max |diff| {d}")


if __name__ == "__main__":
    main()
