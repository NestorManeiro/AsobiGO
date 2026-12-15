/* Copyright (c) 2026 AsobiGO contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/. */
#ifndef GBA_TEXT_TRACE_H
#define GBA_TEXT_TRACE_H

#include <mgba-util/common.h>

CXX_GUARD_START

#include <mgba/core/interface.h>
#include <mgba/internal/arm/arm.h>
#include <mgba-util/vector.h>

/* AsobiGO fase 0: traza de accesos a memoria orientada a localizar
 * la fuente, el flujo de texto y la tabla de caracteres de un juego.
 * Formato documentado en docs/asobigo/TRACE_FORMAT.md. */

#define GBA_TEXT_TRACE_MAGIC "ATRC"
#define GBA_TEXT_TRACE_VERSION 1

enum GBATextTraceKind {
	GBA_TT_READ = 0,
	GBA_TT_WRITE = 1,
	GBA_TT_RUN = 2,
	GBA_TT_DMA = 3,
	GBA_TT_SWI = 4,
	GBA_TT_FRAME = 5,
	GBA_TT_KEYS = 6,
	GBA_TT_MARK = 7,
	GBA_TT_CONT = 8,
};

enum GBATextTraceFlags {
	GBA_TT_FLAG_THUMB = 1,
	GBA_TT_FLAG_BIOS = 2,      /* PC estaba en la BIOS; el campo pc contiene LR */
	GBA_TT_FLAG_WINDOW = 4,    /* registro volcado desde el búfer circular */
	GBA_TT_FLAG_RUN_WRITE = 8, /* RUN de escrituras (si no, de lecturas) */
	GBA_TT_FLAG_MULTIPLE = 16, /* procede de LDM/STM */
};

struct GBATextTraceRecord {
	uint32_t frame;
	uint32_t cycle;
	uint32_t pc;
	uint32_t addr;
	uint32_t value;
	uint8_t kind;
	uint8_t width;
	uint8_t source;
	uint8_t flags;
};
static_assert(sizeof(struct GBATextTraceRecord) == 24, "GBATextTraceRecord debe ocupar 24 bytes");

struct GBATextTraceHeader {
	char magic[4];
	uint32_t version;
	uint32_t recordSize;
	uint32_t romSize;
	uint32_t romCrc32;
	char gameCode[4];
	char title[12];
	uint32_t optionFlags;
	uint32_t windowBefore;
	uint32_t windowAfter;
	uint8_t reserved[16];
};
static_assert(sizeof(struct GBATextTraceHeader) == 64, "GBATextTraceHeader debe ocupar 64 bytes");

struct GBATextTraceOptions {
	bool logRomReads;
	bool logWramReads;
	bool logWramWrites;
	bool logVideoWrites;  /* VRAM, OAM y paleta */
	bool mergeRomRuns;    /* fusiona lecturas secuenciales de ROM del mismo PC */
	bool skipStack;       /* descarta accesos a IWRAM cerca de SP */
	bool skipSoundDMA;    /* descarta DMA hacia los FIFO de sonido */
	/* Modo ventana: si windowBefore o windowAfter > 0, solo se vuelcan los
	 * fotogramas alrededor de cada pulsación de A o de cada MARK. */
	uint32_t windowBefore;
	uint32_t windowAfter;
};

DECLARE_VECTOR(GBATextTraceRecordList, struct GBATextTraceRecord);

struct GBA;
struct GBADMA;
struct VFile;

struct GBATextTrace {
	struct GBA* gba;
	struct VFile* vf;
	struct GBATextTraceOptions opts;
	struct ARMMemory original;
	struct mCoreCallbacks callbacks;
	bool attached;

	uint32_t frame;
	uint64_t frameStart;
	uint16_t lastKeys;

	struct GBATextTraceRecord run;
	uint32_t runLength;
	bool runActive;

	struct GBATextTraceRecordList out;
	struct GBATextTraceRecordList* ring;
	size_t ringSlots;
	size_t ringHead;
	uint32_t recordUntil;
	bool recording;

	uint64_t written;
	uint64_t counts[GBA_TT_CONT + 1];
};

void GBATextTraceOptionsDefaults(struct GBATextTraceOptions* opts);

bool GBATextTraceInit(struct GBATextTrace* trace, struct VFile* vf, const struct GBATextTraceOptions* opts);
void GBATextTraceDeinit(struct GBATextTrace* trace);

bool GBATextTraceAttach(struct GBATextTrace* trace, struct GBA* gba);
void GBATextTraceDetach(struct GBATextTrace* trace);

void GBATextTraceMark(struct GBATextTrace* trace, uint32_t id);
void GBATextTraceFlush(struct GBATextTrace* trace);

/* Ayudas para los frontends: abre path y devuelve una traza lista para
 * GBATextTraceAttach (liberar con GBATextTraceClose). */
struct GBATextTrace* GBATextTraceOpen(const char* path, const struct GBATextTraceOptions* opts);
void GBATextTraceClose(struct GBATextTrace* trace);
/* Interpreta "ANTES:DESPUES" en fotogramas, p. ej. "120:60". */
bool GBATextTraceParseWindow(const char* arg, struct GBATextTraceOptions* opts);
void GBATextTracePrintStats(const struct GBATextTrace* trace);

/* Llamadas desde el núcleo (dma.c y bios.c). */
void GBATextTraceDMAStart(struct GBATextTrace* trace, int number, const struct GBADMA* info);
void GBATextTraceSWI(struct GBATextTrace* trace, int immediate);

CXX_GUARD_END

#endif
