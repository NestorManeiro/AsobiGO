/* Copyright (c) 2026 AsobiGO contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/. */

/* AsobiGO: API en C del núcleo para la app .NET (P/Invoke).
 * Una sola instancia. Registra cada lectura del primer byte de un glifo
 * de la fuente (base + código × tamaño) hecha desde el rango de PC del
 * perfil del juego: así se obtiene el texto según se pinta. */

#include <mgba/core/core.h>
#include <mgba/core/config.h>
#include <mgba/core/serialize.h>
#include <mgba/internal/gba/gba.h>
#include <mgba/internal/arm/arm.h>
#include <mgba-util/audio-buffer.h>
#include <mgba-util/audio-resampler.h>
#include <mgba-util/math.h>
#include <mgba-util/vfs.h>

#define API __declspec(dllexport)
#define WIDTH 240
#define HEIGHT 160
#define EVENTS 8192
#define AUDIO_RATE 48000

static struct mCore* core;
static mColor video[WIDTH * HEIGHT];
static struct ARMMemory original;
static uint32_t fontBase, fontStride = 1, fontCount, pcLo, pcHi;
static uint32_t frame;
static uint32_t evFrame[EVENTS];
static uint16_t evCode[EVENTS];
static uint32_t evPc[EVENTS];
static uint8_t evBreak[EVENTS];
static uint32_t sourceAt, lastSource, lastCode; /* dónde está en la pila el puntero al texto (0 = no se sabe) */
static int evLen;
static struct mAudioBuffer audioOut;
static struct mAudioResampler resampler;
static int speed = 1;

/* Descubrimiento de la fuente: lecturas de datos (ROM y, si se pide, RAM de trabajo)
 * agrupadas en tramos de direcciones seguidas, con el PC de la primera. */
#define RUNS (1 << 18)
#define OPEN 16

struct Run {
	uint32_t pc;
	uint32_t start;
	uint32_t length;
	uint32_t frame;
};

static struct Run runs[RUNS];
static int runLen;
static struct Run openRuns[OPEN];
static uint32_t openUse[OPEN];
static uint32_t openTick;
static uint32_t logRegions;
static bool runMode; /* un glifo = un tramo que empieza en su dirección */

static void _flushRun(struct Run* run) {
	if (logRegions && run->length && runLen < RUNS) {
		runs[runLen++] = *run;
	}
	run->length = 0;
}

/* Devuelve true si la lectura empieza un tramo nuevo. */
static bool _track(uint32_t pc, uint32_t address, uint32_t width, bool first) {
	address &= ~(width > 4 ? 3 : width - 1);
	++openTick;
	int oldest = 0;
	for (int i = 0; i < OPEN; ++i) {
		struct Run* run = &openRuns[i];
		if (run->length) {
			uint32_t end = run->start + run->length;
			/* Sigue el tramo, aunque se salte algún byte, o relee lo último. */
			if (!first && (address == end || (address > end && address - end < 4 && run->pc == pc))) {
				run->length = address + width - run->start;
				openUse[i] = openTick;
				return false;
			}
			if (address >= run->start && address < end && address + width + 4 > end && (address > run->start || width < run->length)) {
				if (address + width > end) {
					run->length = address + width - run->start;
				}
				openUse[i] = openTick;
				return false;
			}
		}
		if (openUse[i] < openUse[oldest]) {
			oldest = i;
		}
	}
	_flushRun(&openRuns[oldest]);
	openRuns[oldest] = (struct Run) { pc, address, width, frame };
	openUse[oldest] = openTick;
	return true;
}

static void _logRead(struct ARMCore* cpu, uint32_t address, uint32_t width) {
	uint32_t region = address >> 24;
	if (region > 0xF || !(logRegions >> region & 1)) {
		return;
	}
	uint32_t pc = cpu->gprs[ARM_PC];
	if (address >= pc && address - pc < 0x1010) {
		return; /* constantes junto al código */
	}
	_track(pc, address, width, false);
}

/* Cada opción de un menú es un texto aparte en la ROM: hay corte si el puntero no sigue
 * donde lo dejó la letra anterior o si por medio está el final del texto (un cero). */
static uint8_t _break(uint32_t code) {
	if (!sourceAt) {
		return 0;
	}
	struct ARMCore* cpu = core->cpu;
	uint32_t source = core->rawRead32(core, cpu->gprs[ARM_SP] + sourceAt, -1);
	uint32_t last = lastSource;
	lastSource = source;
	if (source >> 25 != 4 || last >> 25 != 4 || source == last) {
		return 0;
	}
	uint32_t next = last + (code < 0xFF ? 1 : 2); /* las primeras 255 letras ocupan un byte y las demás, dos */
	return source < last || source - last > 8 || !core->rawRead8(core, next, -1);
}

static void _event(uint32_t offset, uint32_t pc) {
	if (evLen < EVENTS) {
		evBreak[evLen] = _break(lastCode);
		lastCode = offset / fontStride;
		evFrame[evLen] = frame;
		evPc[evLen] = pc;
		evCode[evLen] = offset / fontStride;
		++evLen;
	}
}

static uint32_t lastGlyph = -1, lastPc, lastFrame;

static void _glyph(struct ARMCore* cpu, uint32_t address, uint32_t width) {
	uint32_t offset = address - fontBase;
	if (offset >= fontStride * fontCount) {
		return;
	}
	uint32_t pc = cpu->gprs[ARM_PC];
	if (runMode) {
		/* Una letra siempre empieza tramo, aunque la anterior leída acabe justo donde empieza esta. */
		bool first = !(offset % fontStride);
		if (!logRegions && _track(pc, address, width, first) && first && pc >= pcLo && pc < pcHi) {
			/* Hay rutinas que leen la misma letra desde varias instrucciones: cuenta solo la primera. */
			uint32_t glyph = offset / fontStride;
			if (glyph == lastGlyph && pc != lastPc && frame - lastFrame <= 1) {
				return;
			}
			lastGlyph = glyph;
			lastPc = pc;
			lastFrame = frame;
			_event(offset, pc);
		}
		return;
	}
	if (offset % fontStride || (pcHi && (pc < pcLo || pc >= pcHi))) {
		return;
	}
	_event(offset, pc);
}

#define WIDTH_load32 4
#define WIDTH_load16 2
#define WIDTH_load8 1
#define SHIM(NAME) \
	static uint32_t _shim_ ## NAME(struct ARMCore* cpu, uint32_t address, int* cycleCounter) { \
		if (logRegions) { \
			_logRead(cpu, address, WIDTH_ ## NAME); \
		} \
		_glyph(cpu, address, WIDTH_ ## NAME); \
		return original.NAME(cpu, address, cycleCounter); \
	}

SHIM(load32)
SHIM(load16)
SHIM(load8)

static uint32_t _shim_loadMultiple(struct ARMCore* cpu, uint32_t address, int mask, enum LSMDirection direction, int* cycleCounter) {
	if (logRegions) {
		_logRead(cpu, address & ~3, popcount32(mask) * 4);
	}
	_glyph(cpu, address, popcount32(mask) * 4);
	return original.loadMultiple(cpu, address, mask, direction, cycleCounter);
}

static void _noLog(struct mLogger* logger, int category, enum mLogLevel level, const char* format, va_list args) {
	UNUSED(logger);
	UNUSED(category);
	UNUSED(level);
	UNUSED(format);
	UNUSED(args);
}

static struct mLogger _logger = { .log = _noLog };

API int asobi_open(const char* romPath, const char* savePath) {
	mLogSetDefaultLogger(&_logger);
	core = mCoreFind(romPath);
	if (!core || core->platform(core) != mPLATFORM_GBA) {
		return 0;
	}
	core->init(core);
	mCoreInitConfig(core, NULL);
	core->setVideoBuffer(core, video, WIDTH);
	core->setAudioBufferSize(core, 2048);
	if (!mCoreLoadFile(core, romPath)) {
		return 0;
	}
	mCoreLoadSaveFile(core, savePath, false);
	core->reset(core);
	struct ARMCore* cpu = ((struct GBA*) core->board)->cpu;
	original = cpu->memory;
	cpu->memory.load32 = _shim_load32;
	cpu->memory.load16 = _shim_load16;
	cpu->memory.load8 = _shim_load8;
	cpu->memory.loadMultiple = _shim_loadMultiple;
	mAudioBufferInit(&audioOut, 8192, 2);
	mAudioResamplerInit(&resampler, mINTERPOLATOR_SINC);
	mAudioResamplerSetDestination(&resampler, &audioOut, AUDIO_RATE);
	speed = 1;
	return 1;
}

API void asobi_close(void) {
	mAudioResamplerDeinit(&resampler);
	mAudioBufferDeinit(&audioOut);
	core->unloadROM(core);
	mCoreConfigDeinit(&core->config);
	core->deinit(core);
	core = NULL;
}

API void asobi_set_font(uint32_t base, uint32_t stride, uint32_t count, uint32_t readerLo, uint32_t readerHi) {
	fontBase = base;
	fontStride = stride;
	fontCount = count;
	pcLo = readerLo;
	pcHi = readerHi;
	runMode = false;
}

/* Perfil descubierto por la app: cuenta tramos de lectura, no lecturas sueltas. */
API void asobi_set_runs(int on) {
	runMode = on;
	memset(openRuns, 0, sizeof(openRuns));
}

API void asobi_run_frame(uint32_t keys) {
	core->setKeys(core, keys);
	core->runFrame(core);
	++frame;
}

API uint32_t asobi_frame(void) {
	return frame;
}

API const mColor* asobi_video(void) {
	for (int i = 0; i < WIDTH * HEIGHT; ++i) {
		video[i] |= 0xFF000000;
	}
	return video;
}

API unsigned asobi_audio_rate(void) {
	return AUDIO_RATE;
}

/* A x2 cada fotograma da la mitad de audio: como el audio marca el ritmo, el juego va al doble. */
API void asobi_set_speed(int value) {
	speed = value;
}

/* Muestras estéreo intercaladas a AUDIO_RATE; devuelve pares leídos. El juego puede
 * cambiar la frecuencia del núcleo (SOUNDBIAS) en marcha: se consulta en cada llamada. */
API int asobi_audio(int16_t* samples, int maxPairs) {
	mAudioResamplerSetSource(&resampler, core->getAudioBuffer(core), core->audioSampleRate(core) * speed, true);
	mAudioResamplerProcess(&resampler);
	return mAudioBufferRead(&audioOut, samples, maxPairs);
}

/* Glifos leídos desde la última llamada: fotograma y código. */
/* Qué instrucción leyó cada letra. Llamar antes que a asobi_glyphs, que vacía la lista. */
API void asobi_glyph_pcs(uint32_t* pcs, int max) {
	memcpy(pcs, evPc, (evLen < max ? evLen : max) * sizeof(*pcs));
}

API int asobi_glyphs(uint32_t* frames, uint16_t* codes, int max) {
	int n = evLen < max ? evLen : max;
	memcpy(frames, evFrame, n * sizeof(*frames));
	memcpy(codes, evCode, n * sizeof(*codes));
	evLen = 0;
	return n;
}

/* Letras que empiezan un texto distinto del anterior. Llamar antes que a asobi_glyphs. */
API void asobi_glyph_breaks(uint8_t* breaks, int max) {
	memcpy(breaks, evBreak, evLen < max ? evLen : max);
}

API void asobi_set_source(uint32_t stackOffset) {
	sourceAt = stackOffset;
	lastSource = 0;
}

/* Regiones que registrar, un bit por byte alto de la dirección (0 = nada). */
API void asobi_log(uint32_t regions) {
	logRegions = regions;
	runLen = 0;
	memset(openRuns, 0, sizeof(openRuns));
}

API int asobi_runs(struct Run* out, int max) {
	for (int i = 0; i < OPEN; ++i) {
		_flushRun(&openRuns[i]);
	}
	int n = runLen < max ? runLen : max;
	memcpy(out, runs, n * sizeof(*out));
	runLen = 0;
	return n;
}

/* Copia memoria del juego (sin efectos secundarios). */
API void asobi_peek(uint32_t address, uint8_t* out, int length) {
	for (int i = 0; i < length; ++i) {
		out[i] = core->rawRead8(core, address + i, -1);
	}
}

API int asobi_save_state(const char* path) {
	struct VFile* vf = VFileOpen(path, O_CREAT | O_TRUNC | O_RDWR);
	if (!vf) {
		return 0;
	}
	bool ok = mCoreSaveStateNamed(core, vf, SAVESTATE_SAVEDATA | SAVESTATE_RTC);
	vf->close(vf);
	return ok;
}

/* Sin savedata se conserva la partida del .sav en vez de la que lleva el estado. */
API int asobi_load_state(const char* path, int savedata) {
	struct VFile* vf = VFileOpen(path, O_RDONLY);
	if (!vf) {
		return 0;
	}
	bool ok = mCoreLoadStateNamed(core, vf, SAVESTATE_RTC | (savedata ? SAVESTATE_SAVEDATA : 0));
	vf->close(vf);
	return ok;
}
