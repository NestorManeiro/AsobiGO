/* Copyright (c) 2026 AsobiGO contributors
 *
 * This Source Code Form is subject to the terms of the Mozilla Public
 * License, v. 2.0. If a copy of the MPL was not distributed with this
 * file, You can obtain one at http://mozilla.org/MPL/2.0/. */
#include <mgba/internal/gba/text-trace.h>

#include <mgba/core/timing.h>
#include <mgba/internal/gba/bios.h>
#include <mgba/internal/gba/dma.h>
#include <mgba/internal/gba/gba.h>
#include <mgba/internal/gba/io.h>
#include <mgba/internal/gba/memory.h>
#include <mgba-util/math.h>
#include <mgba-util/vfs.h>

DEFINE_VECTOR(GBATextTraceRecordList, struct GBATextTraceRecord);

#define OUT_FLUSH_THRESHOLD 65536
#define STACK_GUARD 0x200
#define GBA_KEY_A_MASK 1

static void _frameEnded(void* context);

void GBATextTraceOptionsDefaults(struct GBATextTraceOptions* opts) {
	opts->logRomReads = true;
	opts->logWramReads = true;
	opts->logWramWrites = true;
	opts->logVideoWrites = true;
	opts->mergeRomRuns = true;
	opts->skipStack = true;
	opts->skipSoundDMA = true;
	opts->windowBefore = 0;
	opts->windowAfter = 0;
}

static uint32_t _optionFlags(const struct GBATextTraceOptions* opts) {
	return (opts->logRomReads << 0) | (opts->logWramReads << 1) | (opts->logWramWrites << 2) |
	       (opts->logVideoWrites << 3) | (opts->mergeRomRuns << 4) | (opts->skipStack << 5) |
	       (opts->skipSoundDMA << 6);
}

static bool _windowed(const struct GBATextTrace* trace) {
	return trace->ringSlots > 0;
}

bool GBATextTraceInit(struct GBATextTrace* trace, struct VFile* vf, const struct GBATextTraceOptions* opts) {
	memset(trace, 0, sizeof(*trace));
	if (!vf) {
		return false;
	}
	trace->vf = vf;
	if (opts) {
		trace->opts = *opts;
	} else {
		GBATextTraceOptionsDefaults(&trace->opts);
	}
	GBATextTraceRecordListInit(&trace->out, OUT_FLUSH_THRESHOLD);
	if (trace->opts.windowBefore || trace->opts.windowAfter) {
		trace->ringSlots = trace->opts.windowBefore + 1;
		trace->ring = calloc(trace->ringSlots, sizeof(*trace->ring));
		size_t i;
		for (i = 0; i < trace->ringSlots; ++i) {
			GBATextTraceRecordListInit(&trace->ring[i], 4096);
		}
	}
	trace->recording = !_windowed(trace);
	return true;
}

void GBATextTraceDeinit(struct GBATextTrace* trace) {
	if (trace->attached) {
		GBATextTraceDetach(trace);
	}
	GBATextTraceFlush(trace);
	GBATextTraceRecordListDeinit(&trace->out);
	if (trace->ring) {
		size_t i;
		for (i = 0; i < trace->ringSlots; ++i) {
			GBATextTraceRecordListDeinit(&trace->ring[i]);
		}
		free(trace->ring);
		trace->ring = NULL;
	}
	if (trace->vf) {
		trace->vf->close(trace->vf);
		trace->vf = NULL;
	}
}

static void _writeOut(struct GBATextTrace* trace) {
	size_t size = GBATextTraceRecordListSize(&trace->out);
	if (!size || !trace->vf) {
		return;
	}
	trace->vf->write(trace->vf, GBATextTraceRecordListGetPointer(&trace->out, 0), size * sizeof(struct GBATextTraceRecord));
	trace->written += size;
	GBATextTraceRecordListClear(&trace->out);
}

static void _emitRaw(struct GBATextTrace* trace, const struct GBATextTraceRecord* rec) {
	++trace->counts[rec->kind <= GBA_TT_CONT ? rec->kind : GBA_TT_CONT];
	if (trace->recording) {
		*GBATextTraceRecordListAppend(&trace->out) = *rec;
		if (GBATextTraceRecordListSize(&trace->out) >= OUT_FLUSH_THRESHOLD) {
			_writeOut(trace);
		}
	} else if (_windowed(trace)) {
		*GBATextTraceRecordListAppend(&trace->ring[trace->ringHead]) = *rec;
	}
}

static void _flushRun(struct GBATextTrace* trace) {
	if (!trace->runActive) {
		return;
	}
	trace->runActive = false;
	if (trace->runLength > trace->run.width) {
		struct GBATextTraceRecord rec = trace->run;
		rec.kind = GBA_TT_RUN;
		rec.value = trace->runLength;
		_emitRaw(trace, &rec);
	} else {
		_emitRaw(trace, &trace->run);
	}
}

static void _emit(struct GBATextTrace* trace, const struct GBATextTraceRecord* rec) {
	_flushRun(trace);
	_emitRaw(trace, rec);
}

static void _fillCommon(struct GBATextTrace* trace, struct ARMCore* cpu, struct GBATextTraceRecord* rec, uint8_t kind) {
	struct GBA* gba = trace->gba;
	rec->frame = trace->frame;
	rec->cycle = (uint32_t) (mTimingGlobalTime(&gba->timing) - trace->frameStart);
	rec->kind = kind;
	rec->source = cpu->memory.accessSource;
	rec->flags = 0;
	int thumb = cpu->executionMode == MODE_THUMB;
	uint32_t pc = cpu->gprs[ARM_PC] - (thumb ? 2 * WORD_SIZE_THUMB : 2 * WORD_SIZE_ARM);
	if (thumb) {
		rec->flags |= GBA_TT_FLAG_THUMB;
	}
	if ((pc >> BASE_OFFSET) == GBA_REGION_BIOS) {
		rec->flags |= GBA_TT_FLAG_BIOS;
		pc = cpu->gprs[ARM_LR];
	}
	rec->pc = pc;
}

static bool _wantRead(const struct GBATextTrace* trace, struct ARMCore* cpu, uint32_t address) {
	switch (address >> BASE_OFFSET) {
	case GBA_REGION_ROM0:
	case GBA_REGION_ROM0_EX:
	case GBA_REGION_ROM1:
	case GBA_REGION_ROM1_EX:
	case GBA_REGION_ROM2:
	case GBA_REGION_ROM2_EX:
		return trace->opts.logRomReads;
	case GBA_REGION_EWRAM:
		return trace->opts.logWramReads;
	case GBA_REGION_IWRAM:
		if (!trace->opts.logWramReads) {
			return false;
		}
		if (trace->opts.skipStack) {
			uint32_t sp = cpu->gprs[ARM_SP];
			uint32_t a = (address & (GBA_SIZE_IWRAM - 1)) | GBA_BASE_IWRAM;
			if (a + STACK_GUARD >= sp && a < GBA_BASE_IWRAM + GBA_SIZE_IWRAM) {
				return false;
			}
		}
		return true;
	default:
		return false;
	}
}

static bool _wantWrite(const struct GBATextTrace* trace, struct ARMCore* cpu, uint32_t address) {
	switch (address >> BASE_OFFSET) {
	case GBA_REGION_EWRAM:
		return trace->opts.logWramWrites;
	case GBA_REGION_IWRAM:
		if (!trace->opts.logWramWrites) {
			return false;
		}
		if (trace->opts.skipStack) {
			uint32_t sp = cpu->gprs[ARM_SP];
			uint32_t a = (address & (GBA_SIZE_IWRAM - 1)) | GBA_BASE_IWRAM;
			if (a + STACK_GUARD >= sp && a < GBA_BASE_IWRAM + GBA_SIZE_IWRAM) {
				return false;
			}
		}
		return true;
	case GBA_REGION_PALETTE_RAM:
	case GBA_REGION_VRAM:
	case GBA_REGION_OAM:
		return trace->opts.logVideoWrites;
	default:
		return false;
	}
}

static bool _isRom(uint32_t address) {
	return (address >> BASE_OFFSET) >= GBA_REGION_ROM0 && (address >> BASE_OFFSET) <= GBA_REGION_ROM2_EX;
}

static struct GBATextTrace* _traceOf(struct ARMCore* cpu) {
	return ((struct GBA*) cpu->master)->textTrace;
}

static void _logAccess(struct GBATextTrace* trace, struct ARMCore* cpu, uint8_t kind, uint32_t address, uint32_t value, uint8_t width) {
	struct GBATextTraceRecord rec;
	_fillCommon(trace, cpu, &rec, kind);
	rec.addr = address;
	rec.value = value;
	rec.width = width;

	if (kind == GBA_TT_READ && trace->opts.mergeRomRuns && _isRom(address)) {
		if (trace->runActive && trace->run.pc == rec.pc && trace->run.source == rec.source &&
		    trace->run.width == width && trace->run.addr + trace->runLength == address &&
		    trace->run.frame == rec.frame) {
			trace->runLength += width;
			return;
		}
		_flushRun(trace);
		trace->run = rec;
		trace->runLength = width;
		trace->runActive = true;
		return;
	}
	/* Los accesos sueltos no cierran la racha de ROM pendiente: así un bucle
	 * "ldrb desde ROM; strb a RAM" sigue fusionándose. La racha se emite más
	 * tarde, pero conserva el frame y el ciclo de su primera lectura. */
	_emitRaw(trace, &rec);
}

static void _logMultiple(struct GBATextTrace* trace, struct ARMCore* cpu, bool write, uint32_t address, int mask, enum LSMDirection direction) {
	uint32_t count = popcount32(mask);
	if (!count) {
		return;
	}
	uint32_t base = address;
	if (direction & LSM_D) {
		base -= (count << 2) - 4;
		if (direction & LSM_B) {
			base -= 4;
		}
	} else if (direction & LSM_B) {
		base += 4;
	}
	if (write ? !_wantWrite(trace, cpu, base) : !_wantRead(trace, cpu, base)) {
		return;
	}
	struct GBATextTraceRecord rec;
	_fillCommon(trace, cpu, &rec, GBA_TT_RUN);
	rec.addr = base;
	rec.value = count * 4;
	rec.width = 4;
	rec.flags |= GBA_TT_FLAG_MULTIPLE | (write ? GBA_TT_FLAG_RUN_WRITE : 0);
	_emit(trace, &rec);
}

#define READ_SHIM(NAME, WIDTH) \
	static uint32_t _shim_ ## NAME(struct ARMCore* cpu, uint32_t address, int* cycleCounter) { \
		struct GBATextTrace* trace = _traceOf(cpu); \
		uint32_t value = trace->original.NAME(cpu, address, cycleCounter); \
		if (_wantRead(trace, cpu, address)) { \
			_logAccess(trace, cpu, GBA_TT_READ, address, value, WIDTH); \
		} \
		return value; \
	}

#define WRITE_SHIM(NAME, WIDTH, TYPE, MASK) \
	static void _shim_ ## NAME(struct ARMCore* cpu, uint32_t address, TYPE value, int* cycleCounter) { \
		struct GBATextTrace* trace = _traceOf(cpu); \
		if (_wantWrite(trace, cpu, address)) { \
			_logAccess(trace, cpu, GBA_TT_WRITE, address, ((uint32_t) value) & MASK, WIDTH); \
		} \
		trace->original.NAME(cpu, address, value, cycleCounter); \
	}

READ_SHIM(load32, 4)
READ_SHIM(load16, 2)
READ_SHIM(load8, 1)
WRITE_SHIM(store32, 4, int32_t, 0xFFFFFFFFu)
WRITE_SHIM(store16, 2, int16_t, 0xFFFFu)
WRITE_SHIM(store8, 1, int8_t, 0xFFu)

static uint32_t _shim_loadMultiple(struct ARMCore* cpu, uint32_t address, int mask, enum LSMDirection direction, int* cycleCounter) {
	struct GBATextTrace* trace = _traceOf(cpu);
	_logMultiple(trace, cpu, false, address, mask, direction);
	return trace->original.loadMultiple(cpu, address, mask, direction, cycleCounter);
}

static uint32_t _shim_storeMultiple(struct ARMCore* cpu, uint32_t address, int mask, enum LSMDirection direction, int* cycleCounter) {
	struct GBATextTrace* trace = _traceOf(cpu);
	_logMultiple(trace, cpu, true, address, mask, direction);
	return trace->original.storeMultiple(cpu, address, mask, direction, cycleCounter);
}

static void _writeHeader(struct GBATextTrace* trace) {
	struct GBA* gba = trace->gba;
	struct GBATextTraceHeader header;
	memset(&header, 0, sizeof(header));
	memcpy(header.magic, GBA_TEXT_TRACE_MAGIC, 4);
	STORE_32LE(GBA_TEXT_TRACE_VERSION, 0, &header.version);
	STORE_32LE(sizeof(struct GBATextTraceRecord), 0, &header.recordSize);
	STORE_32LE(gba->memory.romSize, 0, &header.romSize);
	STORE_32LE(gba->romCrc32, 0, &header.romCrc32);
	if (gba->memory.rom && gba->memory.romSize >= 0xC0) {
		const uint8_t* rom = (const uint8_t*) gba->memory.rom;
		memcpy(header.title, &rom[0xA0], sizeof(header.title));
		memcpy(header.gameCode, &rom[0xAC], sizeof(header.gameCode));
	}
	STORE_32LE(_optionFlags(&trace->opts), 0, &header.optionFlags);
	STORE_32LE(trace->opts.windowBefore, 0, &header.windowBefore);
	STORE_32LE(trace->opts.windowAfter, 0, &header.windowAfter);
	trace->vf->write(trace->vf, &header, sizeof(header));
}

bool GBATextTraceAttach(struct GBATextTrace* trace, struct GBA* gba) {
	if (trace->attached || gba->textTrace) {
		return false;
	}
	struct ARMCore* cpu = gba->cpu;
	trace->gba = gba;
	trace->frame = 0;
	trace->frameStart = mTimingGlobalTime(&gba->timing);
	trace->lastKeys = gba->keysActive;
	_writeHeader(trace);

	trace->original = cpu->memory;
	cpu->memory.load32 = _shim_load32;
	cpu->memory.load16 = _shim_load16;
	cpu->memory.load8 = _shim_load8;
	cpu->memory.store32 = _shim_store32;
	cpu->memory.store16 = _shim_store16;
	cpu->memory.store8 = _shim_store8;
	cpu->memory.loadMultiple = _shim_loadMultiple;
	cpu->memory.storeMultiple = _shim_storeMultiple;

	memset(&trace->callbacks, 0, sizeof(trace->callbacks));
	trace->callbacks.context = trace;
	trace->callbacks.videoFrameEnded = _frameEnded;
	*mCoreCallbacksListAppend(&gba->coreCallbacks) = trace->callbacks;

	gba->textTrace = trace;
	trace->attached = true;
	return true;
}

void GBATextTraceDetach(struct GBATextTrace* trace) {
	if (!trace->attached) {
		return;
	}
	struct GBA* gba = trace->gba;
	struct ARMCore* cpu = gba->cpu;
	_flushRun(trace);

	/* Solo restauramos si nadie ha encadenado otro shim encima del nuestro. */
	if (cpu->memory.load32 == _shim_load32) {
		cpu->memory.load32 = trace->original.load32;
		cpu->memory.load16 = trace->original.load16;
		cpu->memory.load8 = trace->original.load8;
		cpu->memory.store32 = trace->original.store32;
		cpu->memory.store16 = trace->original.store16;
		cpu->memory.store8 = trace->original.store8;
		cpu->memory.loadMultiple = trace->original.loadMultiple;
		cpu->memory.storeMultiple = trace->original.storeMultiple;
	} else {
		mLOG(GBA_MEM, WARN, "AsobiGO: otro shim de memoria se instaló encima de la traza; se deja encadenado");
	}

	size_t i;
	for (i = 0; i < mCoreCallbacksListSize(&gba->coreCallbacks); ++i) {
		if (memcmp(mCoreCallbacksListGetConstPointer(&gba->coreCallbacks, i), &trace->callbacks, sizeof(trace->callbacks)) == 0) {
			mCoreCallbacksListShift(&gba->coreCallbacks, i, 1);
			break;
		}
	}
	gba->textTrace = NULL;
	trace->attached = false;
	GBATextTraceFlush(trace);
}

void GBATextTraceFlush(struct GBATextTrace* trace) {
	_flushRun(trace);
	_writeOut(trace);
	if (trace->vf && trace->vf->sync) {
		trace->vf->sync(trace->vf, NULL, 0);
	}
}

static void _dumpWindow(struct GBATextTrace* trace) {
	size_t i;
	for (i = 1; i <= trace->ringSlots; ++i) {
		struct GBATextTraceRecordList* slot = &trace->ring[(trace->ringHead + i) % trace->ringSlots];
		size_t j;
		for (j = 0; j < GBATextTraceRecordListSize(slot); ++j) {
			struct GBATextTraceRecord* rec = GBATextTraceRecordListGetPointer(slot, j);
			rec->flags |= GBA_TT_FLAG_WINDOW;
			*GBATextTraceRecordListAppend(&trace->out) = *rec;
		}
		GBATextTraceRecordListClear(slot);
	}
	_writeOut(trace);
}

static void _trigger(struct GBATextTrace* trace) {
	if (!_windowed(trace)) {
		return;
	}
	if (!trace->recording) {
		_flushRun(trace);
		_dumpWindow(trace);
		trace->recording = true;
	}
	trace->recordUntil = trace->frame + trace->opts.windowAfter;
}

static void _emitTriggerSafe(struct GBATextTrace* trace, const struct GBATextTraceRecord* rec, bool trigger) {
	if (trigger) {
		_flushRun(trace);
		_trigger(trace);
	}
	_emit(trace, rec);
}

void GBATextTraceMark(struct GBATextTrace* trace, uint32_t id) {
	if (!trace->attached) {
		return;
	}
	struct GBATextTraceRecord rec;
	_fillCommon(trace, trace->gba->cpu, &rec, GBA_TT_MARK);
	rec.addr = id;
	rec.value = 0;
	rec.width = 0;
	_emitTriggerSafe(trace, &rec, true);
}

void GBATextTraceDMAStart(struct GBATextTrace* trace, int number, const struct GBADMA* info) {
	if (trace->opts.skipSoundDMA && (info->nextDest == GBA_BASE_IO + GBA_REG_FIFO_A_LO || info->nextDest == GBA_BASE_IO + GBA_REG_FIFO_A_LO + 4)) {
		return;
	}
	struct GBATextTraceRecord rec;
	_fillCommon(trace, trace->gba->cpu, &rec, GBA_TT_DMA);
	rec.source = mACCESS_DMA;
	rec.addr = info->nextSource;
	rec.value = info->nextDest;
	rec.width = number;
	_emit(trace, &rec);
	rec.kind = GBA_TT_CONT;
	rec.addr = (uint32_t) info->nextCount;
	rec.value = info->reg;
	_emit(trace, &rec);
}

void GBATextTraceSWI(struct GBATextTrace* trace, int immediate) {
	struct ARMCore* cpu = trace->gba->cpu;
	struct GBATextTraceRecord rec;
	_fillCommon(trace, cpu, &rec, GBA_TT_SWI);
	rec.addr = cpu->gprs[0];
	rec.value = cpu->gprs[1];
	rec.width = immediate & 0xFF;
	_emit(trace, &rec);
	rec.kind = GBA_TT_CONT;
	rec.addr = cpu->gprs[2];
	rec.value = cpu->gprs[3];
	_emit(trace, &rec);
}

static void _frameEnded(void* context) {
	struct GBATextTrace* trace = context;
	struct GBA* gba = trace->gba;
	struct ARMCore* cpu = gba->cpu;
	const uint16_t* io = gba->memory.io;

	uint16_t keys = gba->keysActive;
	bool trigger = false;
	if (keys != trace->lastKeys) {
		struct GBATextTraceRecord krec;
		_fillCommon(trace, cpu, &krec, GBA_TT_KEYS);
		krec.addr = keys;
		krec.value = trace->lastKeys;
		krec.width = 0;
		trigger = (keys & ~trace->lastKeys & GBA_KEY_A_MASK) != 0;
		_emitTriggerSafe(trace, &krec, trigger);
		trace->lastKeys = keys;
	}

	struct GBATextTraceRecord rec;
	_fillCommon(trace, cpu, &rec, GBA_TT_FRAME);
	rec.width = 0;
	rec.addr = io[GBA_REG(DISPCNT)];
	rec.value = io[GBA_REG(BG0CNT)] | (io[GBA_REG(BG1CNT)] << 16);
	_emit(trace, &rec);
	rec.kind = GBA_TT_CONT;
	rec.addr = io[GBA_REG(BG2CNT)] | (io[GBA_REG(BG3CNT)] << 16);
	rec.value = io[GBA_REG(BG0HOFS)] | (io[GBA_REG(BG0VOFS)] << 16);
	_emit(trace, &rec);
	rec.addr = io[GBA_REG(BG1HOFS)] | (io[GBA_REG(BG1VOFS)] << 16);
	rec.value = io[GBA_REG(BG2HOFS)] | (io[GBA_REG(BG2VOFS)] << 16);
	_emit(trace, &rec);
	rec.addr = io[GBA_REG(BG3HOFS)] | (io[GBA_REG(BG3VOFS)] << 16);
	rec.value = 0;
	_emit(trace, &rec);
	_flushRun(trace);

	++trace->frame;
	trace->frameStart = mTimingGlobalTime(&gba->timing);

	if (_windowed(trace)) {
		if (trace->recording && trace->frame > trace->recordUntil) {
			trace->recording = false;
			_writeOut(trace);
		}
		trace->ringHead = (trace->ringHead + 1) % trace->ringSlots;
		GBATextTraceRecordListClear(&trace->ring[trace->ringHead]);
	}
}

struct GBATextTrace* GBATextTraceOpen(const char* path, const struct GBATextTraceOptions* opts) {
	struct VFile* vf = VFileOpen(path, O_CREAT | O_TRUNC | O_WRONLY);
	if (!vf) {
		return NULL;
	}
	struct GBATextTrace* trace = malloc(sizeof(*trace));
	if (!GBATextTraceInit(trace, vf, opts)) {
		vf->close(vf);
		free(trace);
		return NULL;
	}
	return trace;
}

void GBATextTraceClose(struct GBATextTrace* trace) {
	if (!trace) {
		return;
	}
	GBATextTraceDeinit(trace);
	free(trace);
}

bool GBATextTraceParseWindow(const char* arg, struct GBATextTraceOptions* opts) {
	unsigned before = 0;
	unsigned after = 0;
	if (sscanf(arg, "%u:%u", &before, &after) != 2) {
		return false;
	}
	opts->windowBefore = before;
	opts->windowAfter = after;
	return true;
}

void GBATextTracePrintStats(const struct GBATextTrace* trace) {
	static const char* const names[] = { "READ", "WRITE", "RUN", "DMA", "SWI", "FRAME", "KEYS", "MARK", "CONT" };
	printf("AsobiGO trace: %u fotogramas, %llu registros escritos\n", trace->frame, (unsigned long long) trace->written);
	size_t i;
	for (i = 0; i <= GBA_TT_CONT; ++i) {
		printf("  %-5s %llu\n", names[i], (unsigned long long) trace->counts[i]);
	}
}
