// RemoteSocClientCore — qué zonas de la pantalla han cambiado entre dos fotogramas.
// Compara por cuadros de 64x64 y junta los contiguos en rectángulos. Ver include/remotesoc_core.h.

#include "remotesoc_core.h"
#include <cstring>
#include <new>
#include <vector>

namespace {

constexpr int kTile = 64;

struct Differ {
    std::vector<uint8_t> cur, prev;
    std::vector<uint8_t> dirty;
    int width = 0, height = 0;
    bool valid = false; // prev contiene un fotograma
};

void CopyRow(uint8_t* dst, const uint8_t* bgra, int stride, int y, int width, bool half) {
    if (!half) { memcpy(dst, bgra + (size_t)y * stride, (size_t)width * 4); return; }
    const uint8_t* a = bgra + (size_t)(2 * y) * stride;
    const uint8_t* b = a + stride;
    for (int i = 0; i < width * 4; ++i) {
        int s = (i >> 2) * 8 + (i & 3);
        dst[i] = (uint8_t)((a[s] + a[s + 4] + b[s] + b[s + 4] + 2) >> 2);
    }
}

} // namespace

extern "C" REMOTESOC_API void* remotesoc_differ_create(void) { return new (std::nothrow) Differ(); }

extern "C" REMOTESOC_API void remotesoc_differ_destroy(void* handle) { delete static_cast<Differ*>(handle); }

extern "C" REMOTESOC_API int32_t remotesoc_differ_process(void* handle,
    const uint8_t* bgra, int32_t width, int32_t height, int32_t stride, int32_t half, int32_t full,
    RemoteSocRect* rects, int32_t max_rects,
    const uint8_t** out, int32_t* out_width, int32_t* out_height) {
    auto* d = static_cast<Differ*>(handle);
    if (!d || !bgra || !rects || max_rects < 1 || !out || !out_width || !out_height || width < 2 || height < 2) return -1;
    try {
        const int w = half ? width / 2 : width, h = half ? height / 2 : height;
        const size_t row = (size_t)w * 4, size = row * h;
        if (d->width != w || d->height != h) { d->width = w; d->height = h; d->valid = false; }
        d->cur.resize(size);
        d->prev.resize(size);
        const int tw = (w + kTile - 1) / kTile, th = (h + kTile - 1) / kTile;
        d->dirty.assign((size_t)tw * th, 0);

        for (int y = 0; y < h; ++y) {
            uint8_t* c = d->cur.data() + row * y;
            CopyRow(c, bgra, stride, y, w, half != 0);
            const uint8_t* p = d->prev.data() + row * y;
            if (!d->valid || memcmp(c, p, row) == 0) continue;
            uint8_t* flags = d->dirty.data() + (size_t)(y / kTile) * tw;
            for (int t = 0; t < tw; ++t) {
                if (flags[t]) continue;
                size_t from = (size_t)t * kTile * 4, len = row - from < kTile * 4 ? row - from : kTile * 4;
                if (memcmp(c + from, p + from, len) != 0) flags[t] = 1;
            }
        }

        bool whole = full || !d->valid;
        int count = 0;
        long long area = 0;
        for (int ty = 0; ty < th && !whole; ++ty) {
            const uint8_t* flags = d->dirty.data() + (size_t)ty * tw;
            for (int t = 0; t < tw;) {
                if (!flags[t]) { ++t; continue; }
                int end = t + 1;
                // Se salta un hueco de un cuadro: sale más barato que la cabecera de otro JPEG.
                while (end < tw && (flags[end] || (end + 1 < tw && flags[end + 1]))) ++end;
                RemoteSocRect r = {t * kTile, ty * kTile,
                    (end * kTile < w ? end * kTile : w) - t * kTile,
                    ((ty + 1) * kTile < h ? (ty + 1) * kTile : h) - ty * kTile};
                t = end;
                area += (long long)r.width * r.height;
                bool joined = false; // misma franja que la de encima: se alarga
                for (int i = count - 1; i >= 0 && !joined; --i)
                    if (rects[i].x == r.x && rects[i].width == r.width && rects[i].y + rects[i].height == r.y) {
                        rects[i].height += r.height;
                        joined = true;
                    }
                if (joined) continue;
                if (count == max_rects) { whole = true; break; }
                rects[count++] = r;
            }
        }
        if (whole || area * 10 > (long long)w * h * 7) { rects[0] = {0, 0, w, h}; count = 1; }

        d->cur.swap(d->prev); // lo recién capturado pasa a ser el anterior
        d->valid = true;
        *out = d->prev.data();
        *out_width = w;
        *out_height = h;
        return count;
    } catch (const std::bad_alloc&) { return -1; }
}
