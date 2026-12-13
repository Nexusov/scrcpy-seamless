#ifndef SC_HWDEC_H
#define SC_HWDEC_H

#include <libavcodec/avcodec.h>

#include "options.h"

AVCodecContext *
sc_hwdec_clone_unopened_video(const AVCodecContext *original);

// Auto may replace a failed hardware context with a fresh software context.
// The caller owns the final context, including when opening returns an error.
int
sc_hwdec_open_video(AVCodecContext **ctx, const AVCodec *codec,
                    enum sc_hwdec_mode mode);

#ifdef HAVE_D3D11VA
struct SDL_Renderer;

// Main thread only. The caller owns the returned device reference.
AVBufferRef *
sc_hwdec_renderer_device(struct SDL_Renderer *renderer);

const AVFrame *
sc_hwdec_download(const AVFrame *frame, AVFrame *downloaded, AVFrame *planar);

// Promotes the downloaded frame to the existing publishable planar contract.
// scratch is empty on entry. The returned frame is borrowed from the caller.
const AVFrame *
sc_hwdec_to_planar(const AVFrame *downloaded, AVFrame *scratch);
#endif

#endif
