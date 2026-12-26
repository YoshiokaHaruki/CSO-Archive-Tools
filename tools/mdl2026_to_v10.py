#!/usr/bin/env python3
"""
mdl2026_to_v10.py  -  convert CSO "IDST v2026" models back to classic GoldSrc "IDST v10"

    python mdl2026_to_v10.py model.mdl                 -> ./converted/model.mdl  (next to the input)
    python mdl2026_to_v10.py model.mdl -o out.mdl      -> single file
    python mdl2026_to_v10.py models_dir -o out_dir     -> every *.mdl below models_dir
    python mdl2026_to_v10.py model.mdl --info          -> just describe the v2026 file

Requires: Python 3.8+, numpy, Pillow (a recent one: it must be able to decode BC7 DDS).

What the v2026 -> v10 conversion does
-------------------------------------
* Header, bones, bone controllers, hitboxes, attachments, sequences, events and all animation
  data are byte-compatible with v10 and are copied verbatim.  v2026 has 12 extra header bytes,
  so absolute offsets in that block are relocated by -12 (bones end up at 244 like stock files).
* Geometry: v2026 stores one *model-space* vertex buffer (pos, normal, uv, up to 4 bone weights)
  plus a uint32 index list.  v10 stores *bone-local* vertices with exactly ONE bone each, plus
  strip/fan commands.  Each vertex is assigned to its heaviest bone, transformed into that bone's
  local space using the bone bind pose, de-duplicated, and re-emitted as triangle strips.
  Winding is preserved (both formats use the same convention).  Vertices that were blended
  between several bones can no longer blend: expect small deformation differences at joints.
* Textures: BC7 (mip 0) is decoded and converted to 8-bit paletted.  If the texture carries the
  "masked" flag (0x40) palette index 255 becomes the transparent colour.
* The result is validated with a built-in v10 structure checker and a geometry round-trip check.
"""
import argparse
import os
import struct
import sys
from collections import Counter

import numpy as np
from PIL import Image

MAGIC = b"IDST"
V10_VERSION = 10
V10_HEADER_SIZE = 244
SRC_TEX_STRIDE = 96       # v2026 texture record
SRC_BODYPART_STRIDE = 76  # identical to v10
SRC_MODEL_STRIDE = 76     # v10 is 112
SRC_MESH_STRIDE = 32
SRC_VERTEX_STRIDE = 48    # f32 pos[3], f32 normal[3], f32 uv[2], u8 bone[4], u8 weight[4], 8 reserved
FLAG_MASKED = 0x40
MAX_STRIP = 128

# offsets of the fields in studiohdr_t (identical in v10 and v2026 for the first 244 bytes)
H = dict(
    length=72, flags=136,
    numbones=140, boneindex=144, numbonecontrollers=148, bonecontrollerindex=152,
    numhitboxes=156, hitboxindex=160, numseq=164, seqindex=168, numseqgroups=172, seqgroupindex=176,
    numtextures=180, textureindex=184, texturedataindex=188, numskinref=192, numskinfamilies=196,
    skinindex=200, numbodyparts=204, bodypartindex=208, numattachments=212, attachmentindex=216,
    soundtable=220, soundindex=224, soundgroups=228, soundgroupindex=232,
    numtransitions=236, transitionindex=240,
)
# index fields that live inside the "front" block (copied verbatim, relocated by the header shift)
FRONT_INDEX_FIELDS = ("boneindex", "bonecontrollerindex", "hitboxindex", "seqindex", "seqgroupindex",
                      "attachmentindex", "soundindex", "soundgroupindex", "transitionindex")
SEQ_SIZE = 176


class ConvertError(Exception):
    pass


class SkipFile(ConvertError):
    """Input needs no conversion (already v10)."""


# --------------------------------------------------------------------------- small helpers
def i32(d, o):
    return struct.unpack_from("<i", d, o)[0]


def cstr(b):
    return bytes(b).split(b"\0")[0].decode("latin1")


def align4(buf):
    while len(buf) & 3:
        buf.append(0)


def need(d, off, size, what):
    if off < 0 or size < 0 or off + size > len(d):
        raise ConvertError("%s is outside the file (offset %#x, size %d)" % (what, off, size))


def read_header(d):
    if len(d) < V10_HEADER_SIZE or d[:4] != MAGIC:
        raise ConvertError("not an IDST studio model")
    h = {k: i32(d, v) for k, v in H.items()}
    h["version"] = i32(d, 4)
    h["name"] = cstr(d[8:72])
    return h


# --------------------------------------------------------------------------- skeleton maths
def angle_quat(a):
    from math import sin, cos
    sr, cr = sin(a[0] * .5), cos(a[0] * .5)
    sp, cp = sin(a[1] * .5), cos(a[1] * .5)
    sy, cy = sin(a[2] * .5), cos(a[2] * .5)
    return (sr * cp * cy - cr * sp * sy, cr * sp * cy + sr * cp * sy,
            cr * cp * sy - sr * sp * cy, cr * cp * cy + sr * sp * sy)


def quat_mat3(q):
    x, y, z, w = q
    return np.array([
        [1 - 2 * y * y - 2 * z * z, 2 * x * y - 2 * w * z, 2 * x * z + 2 * w * y],
        [2 * x * y + 2 * w * z, 1 - 2 * x * x - 2 * z * z, 2 * y * z - 2 * w * x],
        [2 * x * z - 2 * w * y, 2 * y * z + 2 * w * x, 1 - 2 * x * x - 2 * y * y]])


def bind_matrices(d, h):
    """World matrices (4x4) of every bone in its default pose (mstudiobone_t = 112 bytes)."""
    n, idx = h["numbones"], h["boneindex"]
    need(d, idx, 112 * n, "bone table")
    mats, names = [], []
    for i in range(n):
        o = idx + 112 * i
        names.append(cstr(d[o:o + 32]))
        parent = i32(d, o + 32)
        val = struct.unpack_from("<6f", d, o + 64)
        m = np.eye(4)
        m[:3, :3] = quat_mat3(angle_quat(val[3:6]))
        m[:3, 3] = val[0:3]
        if parent >= 0:
            if parent >= i:
                raise ConvertError("bone %d has parent %d that comes after it" % (i, parent))
            m = mats[parent] @ m
        mats.append(m)
    return mats, names


# --------------------------------------------------------------------------- reading v2026
class SrcMesh:
    def __init__(self, nverts, vbuf, nidx, ibuf, subs):
        self.nverts, self.vbuf, self.nidx, self.ibuf, self.subs = nverts, vbuf, nidx, ibuf, subs


class SrcModel:
    def __init__(self, name, radius, meshes):
        self.name, self.radius, self.meshes = name, radius, meshes


class SrcBodypart:
    def __init__(self, name, base, models):
        self.name, self.base, self.models = name, base, models


def read_submeshes(d, offset, count, indices, skin_refs):
    # Records can be tightly packed uint32 triples or padded for alignment.
    # Keep the original layout only if all its records are valid.
    need(d, offset, count * 12, "submesh table")
    for stride in (16, 12):
        if offset + count * stride > len(d):
            continue
        result = []
        for i in range(count):
            skin, start, size = struct.unpack_from("<3I", d, offset + stride * i)
            if skin >= skin_refs or start % 3 or not size or size % 3 or start + size > indices:
                break
            result.append((skin, start, size))
        else:
            return result
    raise ConvertError("invalid submesh table at offset %d" % offset)


def read_src_bodyparts(d, h):
    out = []
    need(d, h["bodypartindex"], SRC_BODYPART_STRIDE * h["numbodyparts"], "bodypart table")
    for i in range(h["numbodyparts"]):
        o = h["bodypartindex"] + SRC_BODYPART_STRIDE * i
        nmodels, base, mindex = struct.unpack_from("<iii", d, o + 64)
        models = []
        need(d, mindex, SRC_MODEL_STRIDE * nmodels, "model table")
        for j in range(nmodels):
            mo = mindex + SRC_MODEL_STRIDE * j
            radius, nmesh, meshindex = struct.unpack_from("<fii", d, mo + 64)
            need(d, meshindex, SRC_MESH_STRIDE * nmesh, "mesh headers")
            meshes = []
            for k in range(nmesh):
                nv, vp, ni, ip, nsub, sp, _r1, _r2 = struct.unpack_from("<8I", d, meshindex + SRC_MESH_STRIDE * k)
                subs = read_submeshes(d, sp, nsub, ni, h["numskinref"])
                meshes.append(SrcMesh(nv, vp, ni, ip, subs))
            models.append(SrcModel(cstr(d[mo:mo + 64]), radius, meshes))
        out.append(SrcBodypart(cstr(d[o:o + 64]), base, models))
    return out


def read_src_textures(d, h):
    need(d, h["textureindex"], SRC_TEX_STRIDE * h["numtextures"], "texture table")
    out = []
    for i in range(h["numtextures"]):
        o = h["textureindex"] + SRC_TEX_STRIDE * i
        flags, fmt, w, hh, mips, off, size, _ = struct.unpack_from("<8i", d, o + 64)
        out.append(dict(name=cstr(d[o:o + 64]), flags=flags, fmt=fmt, w=w, h=hh, mips=mips, off=off, size=size))
    return out


def describe_src(d):
    h = read_header(d)
    print("version %d  name %r  size %d bytes" % (h["version"], h["name"], len(d)))
    for k in ("numbones", "numbonecontrollers", "numhitboxes", "numseq", "numseqgroups", "numtextures",
              "numskinref", "numskinfamilies", "numbodyparts", "numattachments"):
        print("  %-20s %d" % (k, h[k]))
    for i, bp in enumerate(read_src_bodyparts(d, h)):
        print("bodypart %d %r base=%d" % (i, bp.name, bp.base))
        for j, m in enumerate(bp.models):
            ms = ", ".join("%d verts/%d idx/subs=%s" % (x.nverts, x.nidx, [(s[0], s[2]) for s in x.subs]) for x in m.meshes)
            print("   model %d %r radius=%.2f  %s" % (j, m.name, m.radius, ms))
    for i, t in enumerate(read_src_textures(d, h)):
        print("texture %d %r %dx%d flags=%#x format=%d mips=%d bytes=%d" %
              (i, t["name"], t["w"], t["h"], t["flags"], t["fmt"], t["mips"], t["size"]))


# --------------------------------------------------------------------------- textures
def _dds_bc(w, h, payload, bc7):
    flags = 0x1 | 0x2 | 0x4 | 0x1000 | 0x80000
    head = struct.pack("<IIIIIII", 124, flags, h, w, len(payload), 0, 1) + b"\0" * 44
    pf = struct.pack("<II4sIIIII", 32, 4, b"DX10" if bc7 else b"DXT5", 0, 0, 0, 0, 0)
    caps = struct.pack("<IIIII", 0x1000, 0, 0, 0, 0)
    dx10 = struct.pack("<IIIII", 98, 3, 0, 1, 0) if bc7 else b""
    return b"DDS " + head + pf + caps + dx10 + payload


def decode_texture(d, t, log):
    w, h = t["w"], t["h"]
    nbytes = ((w + 3) // 4) * ((h + 3) // 4) * 16
    need(d, t["off"], nbytes, "texture '%s' pixel data" % t["name"])
    if t["fmt"] != 8:
        log("  warning: texture '%s' has unknown format code %d - assuming BC7" % (t["name"], t["fmt"]))
    payload = bytes(d[t["off"]:t["off"] + nbytes])
    try:
        im = Image.open(__import__("io").BytesIO(_dds_bc(w, h, payload, True)))
        im.load()
    except Exception as e:  # noqa
        raise ConvertError("Pillow could not decode the BC7 texture '%s' (%s). "
                           "Upgrade Pillow: pip install -U pillow" % (t["name"], e))
    return im.convert("RGBA")


def _refine_palette(samples, pal, iters):
    """A few Lloyd (k-means) iterations over the distinct colours, weighted by frequency."""
    uniq, cnt = np.unique(samples.reshape(-1, 3), axis=0, return_counts=True)
    U, C = uniq.astype(np.float32), cnt.astype(np.float32)
    pal = pal.astype(np.float32)
    for _ in range(iters):
        assign = np.empty(len(U), np.int64)
        for s in range(0, len(U), 8192):
            blk = U[s:s + 8192]
            assign[s:s + 8192] = ((blk[:, None, :] - pal[None, :, :]) ** 2).sum(2).argmin(1)
        for k in range(len(pal)):
            sel = assign == k
            if sel.any():
                pal[k] = (U[sel] * C[sel, None]).sum(0) / C[sel].sum()
    return np.clip(np.rint(pal), 0, 255).astype(np.uint8)


def quantize_texture(rgba, masked, dither, threshold, iters=4):
    """-> (index array HxW uint8, palette 256x3 uint8, transparent fraction)
    Palette: Pillow fast-octree, refined with k-means; then (optionally dithered) mapping.
    On the sample models this beat median cut by ~3 dB raw / ~5 dB after blurring."""
    arr = np.array(rgba)
    h, w = arr.shape[:2]
    rgb = arr[..., :3]
    opaque = (arr[..., 3] >= threshold) if masked else np.ones((h, w), bool)
    ncol = 255 if masked else 256
    if opaque.any():
        samples = rgb[opaque]
        q = Image.fromarray(samples.reshape(1, -1, 3), "RGB").quantize(
            colors=ncol, method=Image.Quantize.FASTOCTREE, dither=Image.Dither.NONE)
        used = int(np.array(q).max()) + 1
        pal = np.array(q.getpalette(), dtype=np.uint8).reshape(-1, 3)[:used]
        if iters > 0:
            pal = _refine_palette(samples, pal, iters)
    else:
        pal = np.zeros((1, 3), np.uint8)
    npal = len(pal)
    full = np.empty((256, 3), np.uint8)
    full[:npal] = pal
    full[npal:] = pal[-1]                      # padding = copies of an existing colour
    src = rgb.copy()
    src[~opaque] = pal[0]                      # zero-error filler for transparent texels
    pimg = Image.new("P", (16, 16))
    pimg.putpalette(full.flatten().tolist())
    mapped = Image.fromarray(src, "RGB").quantize(
        palette=pimg, dither=Image.Dither.FLOYDSTEINBERG if dither else Image.Dither.NONE)
    idx = np.array(mapped, dtype=np.uint8)
    idx[idx >= npal] = npal - 1                # lossless: same colour as the padding source
    final = full.copy()
    if masked:
        idx[~opaque] = 255
        final[255] = (0, 0, 255)
    return idx, final, float((~opaque).mean())


def convert_textures(d, h, opts, log):
    out = []
    for i, t in enumerate(read_src_textures(d, h)):
        if (t["fmt"], t["w"], t["h"], t["size"]) == (0, 4, 1, 772):
            # The placeholder already contains four indices and an RGB palette without BC7 compression.
            need(d, t["off"], 772, "placeholder")
            data = d[t["off"]:t["off"] + 772]
            name = t["name"]
            if not opts.keep_texture_names and name.lower().endswith(".dds"):
                name = name[:-4] + ".bmp"
            out.append(dict(name=name[:63], flags=t["flags"], w=4, h=1, pix=data[:4], pal=data[4:]))
            continue
        im = decode_texture(d, t, log)
        w, hh = im.size
        if max(w, hh) > opts.max_texture:
            s = opts.max_texture / float(max(w, hh))
            nw, nh = max(8, int(round(w * s / 8)) * 8), max(8, int(round(hh * s / 8)) * 8)
            log("  texture %d resized %dx%d -> %dx%d (--max-texture %d)" % (i, w, hh, nw, nh, opts.max_texture))
            im = im.resize((nw, nh), Image.LANCZOS)
            w, hh = nw, nh
        masked = bool(t["flags"] & FLAG_MASKED)
        idx, pal, transp = quantize_texture(im, masked, not opts.no_dither, opts.alpha_threshold,
                                              opts.palette_iterations)
        name = t["name"]
        if not opts.keep_texture_names and name.lower().endswith(".dds"):
            name = name[:-4] + ".bmp"
        log("  texture %d %-28r BC7 %dx%d -> 8-bit%s" % (
            i, name, w, hh, (", masked (%.1f%% transparent)" % (transp * 100)) if masked else ""))
        out.append(dict(name=name[:63], flags=t["flags"], w=w, h=hh, pix=idx.tobytes(), pal=pal.tobytes()))
    return out


# --------------------------------------------------------------------------- triangle strips
def build_strips(tris, maxlen=MAX_STRIP):
    """Greedy triangle-strip builder.  Output strips decode (GL parity) to exactly the input
    triangles, winding preserved."""
    m = len(tris)
    T = [tuple(int(x) for x in t) for t in tris]
    edges = {}
    for i, (a, b, c) in enumerate(T):
        for e in ((a, b), (b, c), (c, a)):
            edges.setdefault(e, []).append(i)
    deg = [0] * m
    for i, (a, b, c) in enumerate(T):
        for (u, v) in ((a, b), (b, c), (c, a)):
            deg[i] += sum(1 for j in edges.get((v, u), ()) if j != i)
    used = [False] * m

    def third(tri, e):
        a, b, c = tri
        if (a, b) == e:
            return c
        if (b, c) == e:
            return a
        return b

    def grow(t, rot):
        a, b, c = T[t]
        s = [a, b, c] if rot == 0 else ([b, c, a] if rot == 1 else [c, a, b])
        local = [t]
        seen = {t}
        while len(s) < maxlen:
            n = len(s)
            e = (s[n - 2], s[n - 1]) if (n - 2) % 2 == 0 else (s[n - 1], s[n - 2])
            nxt = None
            for j in edges.get(e, ()):
                if not used[j] and j not in seen:
                    nxt = j
                    break
            if nxt is None:
                break
            s.append(third(T[nxt], e))
            local.append(nxt)
            seen.add(nxt)
        return s, local

    strips = []
    for t in sorted(range(m), key=deg.__getitem__):
        if used[t]:
            continue
        best = None
        for rot in range(3):
            cand = grow(t, rot)
            if best is None or len(cand[0]) > len(best[0]):
                best = cand
        for j in best[1]:
            used[j] = True
        strips.append(best[0])
    return strips


def decode_tricmds(d, off, limit=None):
    """Decode a v10 command stream -> (list of triangles of (vert,norm,s,t), strips, fans, end offset)."""
    tris, strips, fans, p = [], 0, 0, off
    limit = len(d) if limit is None else limit
    while True:
        if p + 2 > limit:
            raise ConvertError("triangle command stream runs past the end of the file")
        n = struct.unpack_from("<h", d, p)[0]
        p += 2
        if n == 0:
            break
        fan = n < 0
        n = abs(n)
        if p + 8 * n > limit:
            raise ConvertError("triangle command stream runs past the end of the file")
        v = [struct.unpack_from("<4h", d, p + 8 * i) for i in range(n)]
        p += 8 * n
        if fan:
            fans += 1
            tris += [(v[0], v[i], v[i + 1]) for i in range(1, n - 1)]
        else:
            strips += 1
            tris += [((v[i], v[i + 1], v[i + 2]) if i % 2 == 0 else (v[i + 1], v[i], v[i + 2])) for i in range(n - 2)]
    return tris, strips, fans, p


# --------------------------------------------------------------------------- geometry conversion
class V10Model:
    def __init__(self, name, radius):
        self.name, self.radius = name, radius
        self.verts = np.zeros((0, 3), "<f4")
        self.vbones = np.zeros(0, np.uint8)
        self.norms = np.zeros((0, 3), "<f4")
        self.nbones = np.zeros(0, np.uint8)
        self.meshes = []   # dicts: skinref, ntris, cmds(bytes)


def _unique_in_order(rows):
    """np.unique(axis=0) but ids follow first appearance.  -> (first_index_per_id, id_per_row)"""
    u, first, inv = np.unique(rows, axis=0, return_index=True, return_inverse=True)
    inv = inv.reshape(-1)
    order = np.argsort(first)
    rank = np.empty(len(order), np.int64)
    rank[order] = np.arange(len(order))
    return first[order], rank[inv]


def uv_dimensions(name, width, height):
    # Measure v10 UVs in pixels of the restored texture rather than the placeholder.
    prefix = name[1:7]
    if (width, height) == (4, 1) and name.startswith("#") and len(name) > 7 and prefix.isascii() and prefix.isdigit():
        w, h = int(prefix[:3]), int(prefix[3:])
        if w and h:
            return w, h
    return width, height


def convert_model(d, sm, bind, numbones, skin_to_tex, tex_dims, stats, log):
    out = V10Model(sm.name, sm.radius)
    Minv = np.array([np.linalg.inv(m) for m in bind])
    Rinv = Minv[:, :3, :3]

    P, Nn, UV, DOM, IDX_PARTS = [], [], [], [], []
    base = 0
    sub_jobs = []   # (skinref, global index array)
    for mesh in sm.meshes:
        nv = mesh.nverts
        if nv == 0 or not mesh.subs:
            continue
        need(d, mesh.vbuf, nv * SRC_VERTEX_STRIDE, "vertex buffer")
        need(d, mesh.ibuf, mesh.nidx * 4, "index buffer")
        raw = np.frombuffer(d, np.uint8, nv * SRC_VERTEX_STRIDE, mesh.vbuf).reshape(nv, SRC_VERTEX_STRIDE)
        f = raw[:, :32].copy().view("<f4").reshape(nv, 8).astype(np.float64)
        bones, wts = raw[:, 32:36], raw[:, 36:40]
        dom = bones[np.arange(nv), wts.argmax(1)].astype(np.int64)
        if dom.max() >= numbones:
            raise ConvertError("model '%s': vertex refers to bone %d but the model has %d bones" % (sm.name, dom.max(), numbones))
        nz = (wts > 0).sum(1)
        stats["multi_bone"] += int((nz > 1).sum())
        stats["weak"] += int((wts.max(1) < 192).sum())   # dominant bone < 75 %
        stats["src_verts"] += nv
        P.append(f[:, 0:3]); Nn.append(f[:, 3:6]); UV.append(f[:, 6:8]); DOM.append(dom)
        idx = np.frombuffer(d, "<u4", mesh.nidx, mesh.ibuf).astype(np.int64)
        if len(idx) and idx.max() >= nv:
            raise ConvertError("model '%s': index %d >= vertex count %d" % (sm.name, idx.max(), nv))
        for skinref, start, count in mesh.subs:
            if count % 3 or start + count > mesh.nidx:
                raise ConvertError("model '%s': bad submesh range (start %d count %d of %d)" % (sm.name, start, count, mesh.nidx))
            sub_jobs.append((skinref, idx[start:start + count] + base))
        base += nv
    if not sub_jobs:
        return out

    P, Nn, UV, DOM = np.concatenate(P), np.concatenate(Nn), np.concatenate(UV), np.concatenate(DOM)
    # model space -> bone-local space of the dominant bone
    Pl = np.einsum("nij,nj->ni", Minv[DOM][:, :3, :3], P) + Minv[DOM][:, :3, 3]
    Nl = np.einsum("nij,nj->ni", Rinv[DOM], Nn)
    Nl /= np.maximum(np.linalg.norm(Nl, axis=1, keepdims=True), 1e-12)
    P32, N32 = Pl.astype("<f4"), Nl.astype("<f4")
    vfirst, vid = _unique_in_order(np.column_stack([P32.view("<u4"), DOM.astype("<u4")]))
    out.verts, out.vbones = P32[vfirst], DOM[vfirst].astype(np.uint8)
    # GoldSrc expects a contiguous range of normals for each mesh.
    # Normals shared across materials need separate indices.
    normal_rows = np.column_stack([N32.view("<u4"), DOM.astype("<u4")])
    normal_indices = []
    normal_base = 0
    jobs = []
    for skinref, gidx in sub_jobs:
        first, ids = _unique_in_order(normal_rows[gidx])
        normal_indices.append(gidx[first])
        jobs.append((skinref, gidx, ids + normal_base, normal_base, len(first)))
        normal_base += len(first)
    nfirst = np.concatenate(normal_indices)
    out.norms, out.nbones = N32[nfirst], DOM[nfirst].astype(np.uint8)
    if len(out.verts) > 32767 or len(out.norms) > 32767:
        raise ConvertError("model '%s' needs %d vertices / %d normals; v10 indices are 16-bit (max 32767)"
                           % (sm.name, len(out.verts), len(out.norms)))
    stats["verts"] += len(out.verts); stats["norms"] += len(out.norms)

    for skinref, gidx, normals, normal_start, normal_count in jobs:
        if skinref >= len(skin_to_tex):
            raise ConvertError("model '%s': submesh skin reference %d is out of range" % (sm.name, skinref))
        W, Hh = tex_dims[skin_to_tex[skinref]]
        s = np.clip(np.rint(UV[gidx, 0] * W), -32768, 32767).astype(np.int64)
        t = np.clip(np.rint(UV[gidx, 1] * Hh), -32768, 32767).astype(np.int64)
        corners = np.column_stack([vid[gidx], normals, s, t])
        cfirst, cid = _unique_in_order(corners)
        ctab = corners[cfirst]
        tris = cid.reshape(-1, 3)
        regular = (tris[:, 0] != tris[:, 1]) & (tris[:, 1] != tris[:, 2]) & (tris[:, 0] != tris[:, 2])
        strips = build_strips(tris[regular])
        # Emit repeated corners as separate commands to avoid ambiguous strip continuation.
        strips.extend(tris[~regular].tolist())
        parts = []
        for st in strips:
            parts.append(np.array([len(st)], "<i2"))
            parts.append(ctab[st].astype("<i2").reshape(-1))
        parts.append(np.array([0], "<i2"))
        ntris = int(sum(len(x) - 2 for x in strips))
        stats["tris"] += ntris; stats["strips"] += len(strips)
        out.meshes.append(dict(skinref=int(skinref), ntris=ntris, cmds=np.concatenate(parts).tobytes(),
                               normal_start=normal_start, normal_count=normal_count))
    return out


# --------------------------------------------------------------------------- assembling v10
def build_v10(d, opts, log):
    h = read_header(d)
    if h["version"] == V10_VERSION:
        raise SkipFile("already a v10 model - nothing to do")
    if h["version"] in (20, 21):
        raise ConvertError("version %d is ICE-encrypted: decrypt it with NARTools' ModelDecryptor first" % h["version"])
    if h["version"] != 2026:
        log("  warning: version %d is not 2026 - trying anyway" % h["version"])
    if len(d) < 256:
        raise ConvertError("file too small")

    src_bone, src_bp = h["boneindex"], h["bodypartindex"]
    shift = V10_HEADER_SIZE - src_bone
    if not (V10_HEADER_SIZE <= src_bone < src_bp):
        raise ConvertError("unexpected layout: bones at %d, bodyparts at %d" % (src_bone, src_bp))
    for k in FRONT_INDEX_FIELDS:
        v = h[k]
        if v and not (src_bone <= v <= src_bp):
            raise ConvertError("field %s=%d points outside the animation/skeleton block" % (k, v))
    for k in ("textureindex", "skinindex", "texturedataindex"):
        if h[k] < src_bp:
            raise ConvertError("field %s lies before the bodypart table - unsupported layout" % k)
    need(d, src_bone, src_bp - src_bone, "skeleton/animation block")

    bind, bone_names = bind_matrices(d, h)
    # ---- front block: verbatim copy + relocation of absolute offsets
    front = bytearray(d[src_bone:src_bp])

    def reloc(pos, what):
        v = struct.unpack_from("<i", front, pos - src_bone)[0]
        if v == 0:
            return
        if not (src_bone <= v <= src_bp):
            raise ConvertError("%s = %d points outside the animation block" % (what, v))
        struct.pack_into("<i", front, pos - src_bone, v + shift)

    need(d, h["seqindex"], SEQ_SIZE * h["numseq"], "sequence table")
    for i in range(h["numseq"]):
        s = h["seqindex"] + SEQ_SIZE * i
        for off, nm in ((52, "eventindex"), (64, "pivotindex"), (88, "automoveposindex"),
                        (92, "automoveangleindex"), (124, "animindex")):
            reloc(s + off, "sequence %d %s" % (i, nm))

    # ---- skin table + texture conversion
    nskin = h["numskinref"] * h["numskinfamilies"]
    need(d, h["skinindex"], 2 * nskin, "skin table")
    skin = list(struct.unpack_from("<%dh" % nskin, d, h["skinindex"]))
    if any(x < 0 or x >= h["numtextures"] for x in skin):
        raise ConvertError("skin table references a texture that does not exist")
    log("textures:")
    textures = convert_textures(d, h, opts, log)
    tex_dims = [uv_dimensions(t["name"], t["w"], t["h"]) for t in textures]
    skin_to_tex = skin[:h["numskinref"]]     # family 0

    # ---- geometry
    log("models:")
    src_bps = read_src_bodyparts(d, h)
    stats = Counter()
    v10_models = []
    for bp in src_bps:
        row = []
        for sm in bp.models:
            st = Counter()
            m = convert_model(d, sm, bind, h["numbones"], skin_to_tex, tex_dims, st, log)
            row.append(m)
            stats.update(st)
            if st["src_verts"]:
                log("  %-24r %5d src verts -> %5d verts + %5d normals, %5d triangles in %4d strips (avg %.1f)" % (
                    sm.name, st["src_verts"], st["verts"], st["norms"], st["tris"], st["strips"],
                    st["tris"] / max(st["strips"], 1)))
                if st["verts"] > 2048:
                    log("    note: %d vertices exceeds the stock GoldSrc limit of 2048 per model "
                        "(the previous CSO format already did this: 3026)" % st["verts"])
        v10_models.append(row)

    # ---- layout
    out = bytearray(d[:V10_HEADER_SIZE])
    out += front
    bp_off = len(out)
    nmodels_total = sum(len(r) for r in v10_models)
    models_off = bp_off + SRC_BODYPART_STRIDE * len(src_bps)
    out += bytes(SRC_BODYPART_STRIDE * len(src_bps) + 112 * nmodels_total)
    mrec = []        # (bodypart table patches)
    model_pos = models_off
    for bi, (bp, row) in enumerate(zip(src_bps, v10_models)):
        struct.pack_into("<64s3i", out, bp_off + SRC_BODYPART_STRIDE * bi, bp.name.encode("latin1"),
                         len(row), bp.base, model_pos)
        for m in row:
            mrec.append((model_pos, m))
            model_pos += 112
    for pos, m in mrec:
        align4(out)
        if len(m.meshes) == 0:
            here = len(out)
            struct.pack_into("<64s i f 10i", out, pos, m.name.encode("latin1"), 0, m.radius,
                             0, here, 0, here, here, 0, here, here, 0, 0)
            continue
        vinfo = len(out); out += m.vbones.tobytes(); align4(out)
        ninfo = len(out); out += m.nbones.tobytes(); align4(out)
        vidx = len(out); out += m.verts.tobytes()
        nidx = len(out); out += m.norms.tobytes()
        meshidx = len(out)
        out += bytes(20 * len(m.meshes))
        for k, ms in enumerate(m.meshes):
            tri = len(out)
            out += ms["cmds"]
            struct.pack_into("<5i", out, meshidx + 20 * k, ms["ntris"], tri, ms["skinref"],
                             ms["normal_count"], ms["normal_start"])
        struct.pack_into("<64s i f 10i", out, pos, m.name.encode("latin1"), 0, m.radius,
                         len(m.meshes), meshidx, len(m.verts), vinfo, vidx, len(m.norms), ninfo, nidx, 0, 0)
    align4(out)
    tex_off = len(out)
    out += bytes(80 * len(textures))
    skin_off = len(out)
    out += struct.pack("<%dh" % nskin, *skin)
    align4(out)
    data_off = len(out)
    for i, t in enumerate(textures):
        pix = len(out)
        out += t["pix"] + t["pal"]
        struct.pack_into("<64s4i", out, tex_off + 80 * i, t["name"].encode("latin1"), t["flags"], t["w"], t["h"], pix)

    # ---- header
    hdr = out
    struct.pack_into("<i", hdr, 4, V10_VERSION)
    for k in FRONT_INDEX_FIELDS:
        if h[k]:
            struct.pack_into("<i", hdr, H[k], h[k] + shift)
    struct.pack_into("<i", hdr, H["bodypartindex"], bp_off)
    struct.pack_into("<i", hdr, H["textureindex"], tex_off)
    struct.pack_into("<i", hdr, H["skinindex"], skin_off)
    struct.pack_into("<i", hdr, H["texturedataindex"], data_off)
    struct.pack_into("<i", hdr, H["length"], len(out))

    res = bytes(out)
    # ---- verification
    if not opts.no_verify:
        errs, warns, _ = verify_v10(res)
        gerrs = verify_geometry(d, res)
        for w_ in warns:
            log("  verify warning: " + w_)
        if errs or gerrs:
            raise ConvertError("output failed verification:\n  " + "\n  ".join(errs + gerrs))
        log("verification: structure OK, geometry round-trip OK")
    if stats["multi_bone"]:
        log("note: %d of %d source vertices were blended between several bones (%d with <75%% on the main bone);"
            " v10 supports one bone per vertex, so each uses its heaviest bone" %
            (stats["multi_bone"], stats["src_verts"], stats["weak"]))
    return res


# --------------------------------------------------------------------------- v10 validator
def verify_v10(d):
    """Structural check of a v10 studio model.  -> (errors, warnings, info)"""
    errs, warns = [], []
    if len(d) < V10_HEADER_SIZE or d[:4] != MAGIC:
        return ["not an IDST file"], [], {}
    h = read_header(d)
    if h["version"] != 10:
        errs.append("version is %d, expected 10" % h["version"])
    if h["length"] != len(d):
        errs.append("length field %d != file size %d" % (h["length"], len(d)))

    def ok(off, size, what):
        if off < 0 or size < 0 or off + size > len(d):
            errs.append("%s out of file (offset %#x size %d)" % (what, off, size))
            return False
        return True

    nb = h["numbones"]
    if ok(h["boneindex"], 112 * nb, "bones"):
        for i in range(nb):
            p = i32(d, h["boneindex"] + 112 * i + 32)
            if not (-1 <= p < i):
                errs.append("bone %d bad parent %d" % (i, p))
    ok(h["hitboxindex"], 32 * h["numhitboxes"], "hitboxes")
    ok(h["attachmentindex"], 88 * h["numattachments"], "attachments")
    ok(h["bonecontrollerindex"], 24 * h["numbonecontrollers"], "bone controllers")
    bad_ch = tot_ch = 0
    if ok(h["seqindex"], SEQ_SIZE * h["numseq"], "sequences"):
        for i in range(h["numseq"]):
            s = h["seqindex"] + SEQ_SIZE * i
            nev, evi, nfr, npiv, pivi = struct.unpack_from("<5i", d, s + 48)
            nbl, ai = struct.unpack_from("<2i", d, s + 120)
            if nfr <= 0:
                errs.append("sequence %d has %d frames" % (i, nfr))
                continue
            ok(evi, 76 * nev, "sequence %d events" % i)
            ok(pivi, 12 * npiv, "sequence %d pivots" % i)
            if not ok(ai, 12 * nb * nbl, "sequence %d animation headers" % i):
                continue
            for b in range(nbl * nb):
                base = ai + 12 * b
                for off in struct.unpack_from("<6H", d, base):
                    if not off:
                        continue
                    tot_ch += 1
                    p, cov, good = base + off, 0, True
                    while cov < nfr:
                        if p + 2 > len(d):
                            good = False
                            break
                        valid, total = d[p], d[p + 1]
                        if total == 0 or valid > total:
                            good = False
                            break
                        cov += total
                        p += 2 + 2 * valid
                    if not good or p > len(d):
                        bad_ch += 1
        if bad_ch:
            errs.append("%d of %d animation channels are malformed" % (bad_ch, tot_ch))
    nt = h["numtextures"]
    tex = []
    if ok(h["textureindex"], 80 * nt, "texture table"):
        for i in range(nt):
            o = h["textureindex"] + 80 * i
            flags, w, hh, idx = struct.unpack_from("<4i", d, o + 64)
            if w <= 0 or hh <= 0:
                errs.append("texture %d bad size %dx%d" % (i, w, hh))
                tex.append((1, 1))
                continue
            ok(idx, w * hh + 768, "texture %d pixels" % i)
            tex.append((w, hh))
    nsk = h["numskinref"] * h["numskinfamilies"]
    if ok(h["skinindex"], 2 * nsk, "skin table"):
        for x in struct.unpack_from("<%dh" % nsk, d, h["skinindex"]):
            if not (0 <= x < nt):
                errs.append("skin table entry %d is not a texture" % x)
    skin = struct.unpack_from("<%dh" % h["numskinref"], d, h["skinindex"]) if nsk and h["skinindex"] + 2 * nsk <= len(d) else ()
    total_tris = total_verts = 0
    if ok(h["bodypartindex"], 76 * h["numbodyparts"], "bodyparts"):
        for bi in range(h["numbodyparts"]):
            o = h["bodypartindex"] + 76 * bi
            nm, _base, mi = struct.unpack_from("<3i", d, o + 64)
            if not ok(mi, 112 * nm, "bodypart %d models" % bi):
                continue
            for j in range(nm):
                mo = mi + 112 * j
                (_t, _r, nmesh, meshi, nv, vinfo, vidx, nn, ninfo, nidx, _ng, _gi) = struct.unpack_from("<ifiiiiiiiiii", d, mo + 64)
                tag = "bodypart %d model %d" % (bi, j)
                ok(vinfo, nv, tag + " vertex bones"); ok(ninfo, nn, tag + " normal bones")
                ok(vidx, 12 * nv, tag + " vertices"); ok(nidx, 12 * nn, tag + " normals")
                if nv and ok(vinfo, nv, tag):
                    if max(d[vinfo:vinfo + nv]) >= nb:
                        errs.append("%s: vertex bone index out of range" % tag)
                if nn and ok(ninfo, nn, tag):
                    if max(d[ninfo:ninfo + nn]) >= nb:
                        errs.append("%s: normal bone index out of range" % tag)
                if nv and ok(vidx, 12 * nv, tag):
                    if not np.isfinite(np.frombuffer(d, "<f4", 3 * nv, vidx)).all():
                        errs.append("%s: non-finite vertex" % tag)
                if not ok(meshi, 20 * nmesh, tag + " meshes"):
                    continue
                total_verts += nv
                normal_start = 0
                for k in range(nmesh):
                    ntri, tri, sref, normal_count, first = struct.unpack_from("<5i", d, meshi + 20 * k)
                    if first != normal_start or normal_count < 0 or normal_start + normal_count > nn:
                        errs.append("%s mesh %d: invalid normal range" % (tag, k))
                    normal_start += normal_count
                    if sref < 0 or sref >= h["numskinref"]:
                        errs.append("%s mesh %d: skinref %d" % (tag, k, sref))
                    elif skin and sref < len(skin) and skin[sref] < len(tex):
                        W, Hh = tex[skin[sref]]
                    else:
                        W, Hh = 1 << 15, 1 << 15
                    if not (0 <= tri < len(d)):
                        errs.append("%s mesh %d: tricmds offset" % (tag, k))
                        continue
                    try:
                        tris, _s, _f, _e = decode_tricmds(d, tri)
                    except (ConvertError, struct.error) as e:
                        errs.append("%s mesh %d: %s" % (tag, k, e))
                        continue
                    if len(tris) != ntri:
                        errs.append("%s mesh %d: numtris=%d but commands give %d" % (tag, k, ntri, len(tris)))
                    total_tris += len(tris)
                    for t in tris:
                        for (v, n, s, tt) in t:
                            if not (0 <= v < nv and first <= n < normal_start):
                                errs.append("%s mesh %d: vertex/normal index out of range" % (tag, k))
                                break
                        else:
                            continue
                        break
    return errs, warns, dict(tris=total_tris, verts=total_verts)


def _match_triangles(ep, es, gp, gs, cell=0.02):
    """Order-independent comparison of two triangle sets (positions (n,3,3), st (n,3,2)).
    Corners are hashed on a grid; a few shifted grids make float noise at cell borders harmless.
    -> (unmatched count, min cosine between matched face normals, 0)"""
    def keys(P, S, idx, shift):
        q = np.floor((P[idx] + shift) / cell).astype(np.int64)
        r = np.rint(S[idx]).astype(np.int64)
        rows = np.concatenate([q, r], -1)
        out = []
        for row in rows.tolist():
            c = [tuple(x) for x in row]
            # When two corners match, compare the full cycle instead of taking the first minimum.
            out.append(min(tuple(c[i:] + c[:i]) for i in range(3)))
        return out

    def normals(P):
        n = np.cross(P[:, 1] - P[:, 0], P[:, 2] - P[:, 0])
        ln = np.linalg.norm(n, axis=1, keepdims=True)
        n = n / np.maximum(ln, 1e-20)
        n[ln[:, 0] < 2e-3] = 0.0           # sliver triangles: orientation is numerical noise
        return n
    en, gn = normals(ep), normals(gp)
    ex = np.arange(len(ep))
    gt = np.arange(len(gp))
    min_dot = 1.0
    for shift in (0.0, cell / 3, 2 * cell / 3):
        if not len(gt):
            break
        table = {}
        for i, k in zip(ex, keys(ep, es, ex, shift)):
            table.setdefault(k, []).append(i)
        still_g = []
        used = set()
        for j, k in zip(gt, keys(gp, gs, gt, shift)):
            lst = table.get(k)
            if lst:
                i = lst.pop()
                used.add(i)
                if en[i].any() and gn[j].any():
                    min_dot = min(min_dot, float(en[i] @ gn[j]))
            else:
                still_g.append(j)
        ex = np.array([i for i in ex if i not in used], dtype=np.int64)
        gt = np.array(still_g, dtype=np.int64)
    return int(len(gt) + abs(len(ex) - len(gt))), min_dot, 0


def verify_geometry(src, dst):
    """Re-read the converted file, rebuild world-space triangles and compare with the v2026 input:
    triangle centroids, face normals (=winding) and UV pixel positions must agree."""
    errs = []
    sh, dh = read_header(src), read_header(dst)
    bind, _ = bind_matrices(dst, dh)
    sbind, _ = bind_matrices(src, sh)
    if not np.allclose(np.array(bind), np.array(sbind)):
        errs.append("skeleton changed during conversion")
    # texture dims of the output (for UV px comparison)
    dtex = []
    for i in range(dh["numtextures"]):
        _f, w, hh, _i = struct.unpack_from("<4i", dst, dh["textureindex"] + 80 * i + 64)
        off = dh["textureindex"] + 80 * i
        dtex.append(uv_dimensions(cstr(dst[off:off + 64]), w, hh))
    dskin = struct.unpack_from("<%dh" % dh["numskinref"], dst, dh["skinindex"])
    sbps = read_src_bodyparts(src, sh)
    for bi, bp in enumerate(sbps):
        nm, _b, mi = struct.unpack_from("<3i", dst, dh["bodypartindex"] + 76 * bi + 64)
        for j, sm in enumerate(bp.models):
            mo = mi + 112 * j
            (_t, _r, nmesh, meshi, nv, vinfo, vidx, nn, ninfo, nidx, _a, _b2) = struct.unpack_from("<ifiiiiiiiiii", dst, mo + 64)
            exp = []
            for mesh in sm.meshes:
                if not mesh.nverts or not mesh.subs:
                    continue
                raw = np.frombuffer(src, np.uint8, mesh.nverts * SRC_VERTEX_STRIDE, mesh.vbuf).reshape(mesh.nverts, -1)
                f = raw[:, :32].copy().view("<f4").reshape(mesh.nverts, 8).astype(np.float64)
                ids = np.frombuffer(src, "<u4", mesh.nidx, mesh.ibuf).astype(np.int64)
                for skinref, start, count in mesh.subs:
                    sl = ids[start:start + count].reshape(-1, 3)
                    W, Hh = dtex[dskin[skinref]]
                    pos = f[sl][:, :, :3]
                    st = np.stack([np.rint(f[sl][:, :, 6] * W), np.rint(f[sl][:, :, 7] * Hh)], -1)
                    exp.append((skinref, pos, st))
            V = np.frombuffer(dst, "<f4", 3 * nv, vidx).reshape(-1, 3).astype(np.float64) if nv else np.zeros((0, 3))
            VB = np.frombuffer(dst, np.uint8, nv, vinfo) if nv else np.zeros(0, np.uint8)
            W_ = np.array([(bind[b] @ np.append(v, 1))[:3] for v, b in zip(V, VB)]) if nv else V
            got = []
            for k in range(nmesh):
                ntri, tri, sref, _nn, _ni = struct.unpack_from("<5i", dst, meshi + 20 * k)
                tris, _s, _f, _e = decode_tricmds(dst, tri)
                a = np.array(tris, dtype=np.int64)          # (n,3,4)
                got.append((sref, W_[a[:, :, 0]], a[:, :, 2:4].astype(np.float64)))
            tag = "model '%s'" % sm.name
            if len(exp) != len(got):
                errs.append("%s: %d submeshes in, %d out" % (tag, len(exp), len(got)))
                continue
            for (er, ep, es), (gr, gp, gs) in zip(sorted(exp, key=lambda x: x[0]), sorted(got, key=lambda x: x[0])):
                if er != gr or len(ep) != len(gp):
                    errs.append("%s: triangle count %d -> %d" % (tag, len(ep), len(gp)))
                    continue

                unmatched, min_dot, st_err = _match_triangles(ep, es, gp, gs)
                if unmatched:
                    errs.append("%s: %d of %d triangles do not match the source geometry" % (tag, unmatched, len(ep)))
                if min_dot < 0.98:
                    errs.append("%s: face orientation (winding) changed" % tag)
    return errs


# --------------------------------------------------------------------------- CLI
def collect_inputs(paths):
    files = []
    for p in paths:
        if os.path.isdir(p):
            for root, _dirs, names in os.walk(p):
                files += [os.path.join(root, n) for n in sorted(names) if n.lower().endswith(".mdl")]
        else:
            files.append(p)
    return files


def main(argv=None):
    ap = argparse.ArgumentParser(description="Convert CSO IDST v2026 models to GoldSrc IDST v10.")
    ap.add_argument("inputs", nargs="+", help=".mdl files or directories")
    ap.add_argument("-o", "--output", help="output file (single input ending in .mdl) or directory "
                                           "(default: <input dir>/converted)")
    ap.add_argument("--info", action="store_true", help="only describe the input files")
    ap.add_argument("--no-dither", action="store_true", help="no Floyd-Steinberg dithering when paletting textures")
    ap.add_argument("--palette-iterations", type=int, default=4,
                    help="k-means refinement passes for the 8-bit palette (0 = off, default 4)")
    ap.add_argument("--alpha-threshold", type=int, default=128, help="alpha below this is transparent in masked textures")
    ap.add_argument("--max-texture", type=int, default=512, help="downscale textures larger than this (default 512)")
    ap.add_argument("--keep-texture-names", action="store_true", help="do not rename .dds textures to .bmp")
    ap.add_argument("--no-verify", action="store_true", help="skip the built-in verification")
    ap.add_argument("-q", "--quiet", action="store_true")
    opts = ap.parse_args(argv)
    log = (lambda *_: None) if opts.quiet else print

    files = collect_inputs(opts.inputs)
    if not files:
        ap.error("no input files")
    single_out = opts.output and opts.output.lower().endswith(".mdl") and len(files) == 1
    failures = done = skipped = 0
    for path in files:
        try:
            try:
                with open(path, "rb") as fh:
                    data = fh.read()
            except OSError as e:
                raise ConvertError("cannot read file: %s" % e.strerror)
            if opts.info:
                print("== " + path)
                describe_src(data)
                continue
            log("== " + path)
            res = build_v10(data, opts, log)
            if single_out:
                dst = opts.output
            else:
                odir = opts.output or os.path.join(os.path.dirname(os.path.abspath(path)), "converted")
                dst = os.path.join(odir, os.path.basename(path))
            if os.path.abspath(dst) == os.path.abspath(path):
                raise ConvertError("refusing to overwrite the input file")
            os.makedirs(os.path.dirname(os.path.abspath(dst)), exist_ok=True)
            try:
                with open(dst, "wb") as fh:
                    fh.write(res)
            except OSError as e:
                raise ConvertError("cannot write %s: %s" % (dst, e.strerror))
            done += 1
            log("-> %s  (%d -> %d bytes)" % (dst, len(data), len(res)))
        except SkipFile as e:
            skipped += 1
            print("SKIP %s: %s" % (path, e))
        except ConvertError as e:
            failures += 1
            print("ERROR %s: %s" % (path, e), file=sys.stderr)
    if len(files) > 1 and not opts.info:
        print("done: %d converted, %d skipped, %d failed" % (done, skipped, failures))
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main())
