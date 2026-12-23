/* MSC Co-op voice: Opus encode/decode and RNNoise behind a tiny C API for P/Invoke from the mod. */
#include <stdlib.h>
#include "opus.h"
#include "rnnoise.h"
#define API __declspec(dllexport)

API void* mv_enc_create(int bitrate)
{
    int err = 0;
    OpusEncoder* e = opus_encoder_create(48000, 1, OPUS_APPLICATION_VOIP, &err);
    if (err != OPUS_OK) return 0;
    opus_encoder_ctl(e, OPUS_SET_BITRATE(bitrate));
    opus_encoder_ctl(e, OPUS_SET_COMPLEXITY(8));
    opus_encoder_ctl(e, OPUS_SET_INBAND_FEC(1));
    opus_encoder_ctl(e, OPUS_SET_PACKET_LOSS_PERC(5));
    opus_encoder_ctl(e, OPUS_SET_SIGNAL(OPUS_SIGNAL_VOICE));
    return e;
}
API void mv_enc_bitrate(void* e, int bitrate) { if (e) opus_encoder_ctl((OpusEncoder*)e, OPUS_SET_BITRATE(bitrate)); }
API int mv_encode(void* e, const float* pcm, int frame, unsigned char* out, int max) { return e ? opus_encode_float((OpusEncoder*)e, pcm, frame, out, max) : -1; }
API void mv_enc_free(void* e) { if (e) opus_encoder_destroy((OpusEncoder*)e); }

API void* mv_dec_create(void) { int err = 0; OpusDecoder* d = opus_decoder_create(48000, 1, &err); return err == OPUS_OK ? d : 0; }
/* data == 0 / len == 0: packet lost, conceal */
API int mv_decode(void* d, const unsigned char* data, int len, float* pcm, int frame) { return d ? opus_decode_float((OpusDecoder*)d, len > 0 ? data : 0, len, pcm, frame, 0) : -1; }
API void mv_dec_free(void* d) { if (d) opus_decoder_destroy((OpusDecoder*)d); }

/* RNNoise: 480 samples at 48 kHz in the int16 range, cleaned in place; returns the voice probability */
API void* mv_dn_create(void) { return rnnoise_create(0); }
API float mv_denoise(void* st, float* frame480) { return st ? rnnoise_process_frame((DenoiseState*)st, frame480, frame480) : 0.f; }
API void mv_dn_free(void* st) { if (st) rnnoise_destroy((DenoiseState*)st); }
