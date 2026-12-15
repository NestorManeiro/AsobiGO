/* Copyright (c) 2013-2023 Jeffrey Pfau
*  Copyright (c) 2022 Felix Jones
*
* This Source Code Form is subject to the terms of the Mozilla Public
* License, v. 2.0. If a copy of the MPL was not distributed with this
* file, You can obtain one at http://mozilla.org/MPL/2.0/. */

#include <mgba/core/cheats.h>
#include <mgba/core/config.h>
#include <mgba/core/core.h>
#include <mgba/core/log.h>
#include <mgba/core/serialize.h>
#include <mgba/debugger/debugger.h>
#ifdef M_CORE_GBA
#include <mgba/internal/gba/gba.h>
#include <mgba/internal/gba/text-trace.h>
#endif
#ifdef M_CORE_GB
#include <mgba/internal/sm83/sm83.h>
#endif
#ifdef ENABLE_SCRIPTING
#include <mgba/script.h>
#include <mgba/core/scripting.h>
#endif

#include <mgba/feature/commandline.h>
#include <mgba-util/vector.h>
#include <mgba-util/vfs.h>

#include <errno.h>
#include <signal.h>

#define HEADLESS_OPTIONS "S:R:F:P:D:T:"
static const char* const headlessUsage =
	"Additional options:\n"
	"  -S SWI           Run until specified SWI call before exiting\n"
	"  -F FRAMES        Exit after FRAMES frames\n"
	"  -P PERIOD        Press A for 4 frames every PERIOD frames (START every 10th)\n"
	"  -D DIR           Save a PNG screenshot to DIR every 600 frames\n"
	"  -T FRAME         Start the AsobiGO trace at FRAME\n"
	"  -R REGISTER      General purpose register to return as exit code\n"
#ifdef M_CORE_GBA
	"  --asobi-trace FILE     Write an AsobiGO text trace (GBA only)\n"
	"  --asobi-window B:A     Only keep B frames before and A after each A press/mark\n"
#endif
#ifdef ENABLE_SCRIPTING
	"  --script FILE    Run a script on start. Can be passed multiple times\n"
#endif
	;

struct HeadlessOpts {
	int exitSwiImmediate;
	char* returnCodeRegister;
	struct StringList scripts;
	char* asobiTrace;
#ifdef M_CORE_GBA
	struct GBATextTraceOptions asobiOpts;
#endif
};

static void _headlessShutdown(int signal);
static bool _parseHeadlessOpts(struct mSubParser* parser, int option, const char* arg);
static bool _parseLongHeadlessOpts(struct mSubParser* parser, const char* option, const char* arg);
static bool _parseSwi(const char* regStr, int* oSwi);

static bool _headlessCheckResiger(void);

static struct mCore* core;

static bool _dispatchExiting = false;
static unsigned long _maxFrames = 0;
static unsigned long _pressPeriod = 0;
static unsigned long _traceStart = 0;
static const char* _shotDir = NULL;
static int _exitCode = 0;
static struct mStandardLogger _logger;

static void _headlessCallback(void* context);
#ifdef M_CORE_GBA
static void _headlessSwi16(struct ARMCore* cpu, int immediate);
static void _headlessSwi32(struct ARMCore* cpu, int immediate);

static int _exitSwiImmediate;
static char* _returnCodeRegister;

void (*_armSwi16)(struct ARMCore* cpu, int immediate);
void (*_armSwi32)(struct ARMCore* cpu, int immediate);
#endif

int main(int argc, char * argv[]) {
	signal(SIGINT, _headlessShutdown);

	bool cleanExit = false;
	int uncleanExit = 1;
	size_t i;

	struct HeadlessOpts headlessOpts = { 3, NULL };
	StringListInit(&headlessOpts.scripts, 0);
	headlessOpts.asobiTrace = NULL;
#ifdef M_CORE_GBA
	GBATextTraceOptionsDefaults(&headlessOpts.asobiOpts);
	struct GBATextTrace* asobiTrace = NULL;
#endif
	struct mSubParser subparser = {
		.usage = headlessUsage,
		.parse = _parseHeadlessOpts,
		.parseLong = _parseLongHeadlessOpts,
		.extraOptions = HEADLESS_OPTIONS,
		.longOptions = (struct mOption[]) {
			{
				.name = "script",
				.arg = true,
			},
			{
				.name = "asobi-trace",
				.arg = true,
			},
			{
				.name = "asobi-window",
				.arg = true,
			},
			{0}
		},
		.opts = &headlessOpts
	};

	struct mArguments args;
	bool parsed = mArgumentsParse(&args, argc, argv, &subparser, 1);
	if (!args.fname) {
		parsed = false;
	}
	if (!parsed || args.showHelp) {
		usage(argv[0], NULL, NULL, &subparser, 1);
		uncleanExit = !parsed;
		goto argsExit;
	}
	if (args.showVersion) {
		version(argv[0]);
		uncleanExit = 0;
		goto argsExit;
	}
	core = mCoreFind(args.fname);
	if (!core) {
		goto argsExit;
	}
	core->init(core);
	mCoreInitConfig(core, "headless");
	mArgumentsApply(&args, NULL, 0, &core->config);

	mCoreConfigSetDefaultValue(&core->config, "idleOptimization", "remove");
	mCoreConfigSetDefaultIntValue(&core->config, "logToStdout", true);
	mCoreLoadConfig(core);

	mStandardLoggerInit(&_logger);
	mStandardLoggerConfig(&_logger, &core->config);
	mLogSetDefaultLogger(&_logger.d);

	struct mCoreCallbacks callbacks = {0};

	_returnCodeRegister = headlessOpts.returnCodeRegister;
	if (!_headlessCheckResiger()) {
		goto loadError;
	}

	switch (core->platform(core)) {
#ifdef M_CORE_GBA
	case mPLATFORM_GBA:
		((struct GBA*) core->board)->hardCrash = false;
		_exitSwiImmediate = headlessOpts.exitSwiImmediate;

		if (_exitSwiImmediate == 3) {
			// Hook into SWI 3 (shutdown)
			callbacks.shutdown = _headlessCallback;
			core->addCoreCallbacks(core, &callbacks);
		} else {
			// Custom SWI hooks
			_armSwi16 = ((struct GBA*) core->board)->cpu->irqh.swi16;
			((struct GBA*) core->board)->cpu->irqh.swi16 = _headlessSwi16;
			_armSwi32 = ((struct GBA*) core->board)->cpu->irqh.swi32;
			((struct GBA*) core->board)->cpu->irqh.swi32 = _headlessSwi32;
		}
		break;
#endif
#ifdef M_CORE_GB
	case mPLATFORM_GB:
		callbacks.shutdown = _headlessCallback;
		core->addCoreCallbacks(core, &callbacks);
		break;
#endif
	default:
		goto loadError;
	}

	if (!mCoreLoadFile(core, args.fname)) {
		goto loadError;
	}

#ifdef ENABLE_DEBUGGERS
	struct mDebugger debugger;
	mDebuggerInit(&debugger);
	bool hasDebugger = mArgumentsApplyDebugger(&args, core, &debugger);

	if (hasDebugger) {
		mDebuggerAttach(&debugger, core);
		mDebuggerEnter(&debugger, DEBUGGER_ENTER_MANUAL, NULL);
	} else {
		mDebuggerDeinit(&debugger);
	}
#endif

	mColor* videoBuffer = NULL;
	if (_shotDir) {
		unsigned w, h;
		core->baseVideoSize(core, &w, &h);
		videoBuffer = calloc(w * h, sizeof(mColor));
		core->setVideoBuffer(core, videoBuffer, w);
	}

	core->reset(core);

	mArgumentsApplyFileLoads(&args, core);

	struct VFile* savestate = NULL;
	if (args.savestate) {
		savestate = VFileOpen(args.savestate, O_RDONLY);
	}
	if (savestate) {
		mCoreLoadStateNamed(core, savestate, 0);
		savestate->close(savestate);
	}

#ifdef M_CORE_GBA
	if (headlessOpts.asobiTrace && core->platform(core) == mPLATFORM_GBA) {
		asobiTrace = GBATextTraceOpen(headlessOpts.asobiTrace, &headlessOpts.asobiOpts);
		if (!asobiTrace || (!_traceStart && !GBATextTraceAttach(asobiTrace, core->board))) {
			mLOG(STATUS, ERROR, "Could not open AsobiGO trace \"%s\"", headlessOpts.asobiTrace);
			GBATextTraceClose(asobiTrace);
			asobiTrace = NULL;
		}
	}
#endif

#ifdef ENABLE_SCRIPTING
	struct mScriptContext scriptContext;

	if (StringListSize(&headlessOpts.scripts)) {
		mScriptContextInit(&scriptContext);
		mScriptContextAttachStdlib(&scriptContext);
		mScriptContextAttachImage(&scriptContext);
		mScriptContextAttachLogger(&scriptContext, NULL);
		mScriptContextAttachSocket(&scriptContext);
#ifdef USE_JSON_C
		mScriptContextAttachStorage(&scriptContext);
#endif
		mScriptContextRegisterEngines(&scriptContext);

		mScriptContextAttachCore(&scriptContext, core);

		for (i = 0; i < StringListSize(&headlessOpts.scripts); ++i) {
			if (!mScriptContextLoadFile(&scriptContext, *StringListGetPointer(&headlessOpts.scripts, i))) {
				mLOG(STATUS, ERROR, "Failed to load script \"%s\"", *StringListGetPointer(&headlessOpts.scripts, i));
				goto scriptsError;
			}
		}
	}
#endif

#ifdef ENABLE_DEBUGGERS
	if (hasDebugger) {
		do {
			mDebuggerRun(&debugger);
		} while (!_dispatchExiting && debugger.state != DEBUGGER_SHUTDOWN);
	} else
#endif
	do {
		uint32_t frame = core->frameCounter(core);
#ifdef M_CORE_GBA
		if (asobiTrace && _traceStart && frame == _traceStart) {
			GBATextTraceAttach(asobiTrace, core->board);
		}
#endif
		if (_pressPeriod) {
			unsigned long p = frame % _pressPeriod;
			uint32_t key = (frame / _pressPeriod) % 10 == 9 ? 8 : 1;
			core->setKeys(core, p < 4 ? key : 0);
		}
		if (_shotDir && frame % 600 == 0) {
			char path[1024];
			snprintf(path, sizeof(path), "%s/f%06u.png", _shotDir, frame);
			struct VFile* vf = VFileOpen(path, O_CREAT | O_TRUNC | O_WRONLY);
			if (vf) {
				mCoreTakeScreenshotVF(core, vf);
				vf->close(vf);
			}
		}
		core->runLoop(core);
	} while (!_dispatchExiting && !(_maxFrames && core->frameCounter(core) >= _maxFrames));
	cleanExit = true;

scriptsError:
#ifdef M_CORE_GBA
	if (asobiTrace) {
		GBATextTraceDetach(asobiTrace);
		GBATextTracePrintStats(asobiTrace);
		GBATextTraceClose(asobiTrace);
		asobiTrace = NULL;
	}
#endif
	core->unloadROM(core);

#ifdef ENABLE_SCRIPTING
	if (StringListSize(&headlessOpts.scripts)) {
		mScriptContextDeinit(&scriptContext);
	}
#endif

#ifdef ENABLE_DEBUGGERS
	if (hasDebugger) {
		core->detachDebugger(core);
		mDebuggerDeinit(&debugger);
	}
#endif

loadError:
	mStandardLoggerDeinit(&_logger);
	mCoreConfigDeinit(&core->config);
	core->deinit(core);
	if (_returnCodeRegister) {
		free(_returnCodeRegister);
	}

argsExit:
	for (i = 0; i < StringListSize(&headlessOpts.scripts); ++i) {
		free(*StringListGetPointer(&headlessOpts.scripts, i));
	}
	StringListDeinit(&headlessOpts.scripts);
	free(headlessOpts.asobiTrace);
	mArgumentsDeinit(&args);

	return cleanExit ? _exitCode : uncleanExit;
}

static void _headlessShutdown(int signal) {
	UNUSED(signal);
	_dispatchExiting = true;
}

static bool _headlessCheckResiger(void) {
	if (!_returnCodeRegister) {
		return true;
	}

	const struct mCoreRegisterInfo* registers;
	const struct mCoreRegisterInfo* reg = NULL;
	size_t regCount = core->listRegisters(core, &registers);
	size_t i;
	for (i = 0; i < regCount; ++i) {
		if (strcasecmp(_returnCodeRegister, registers[i].name) == 0) {
			reg = &registers[i];
			break;
		}
		if (registers[i].aliases) {
			size_t j;
			for (j = 0; registers[i].aliases[j]; ++j) {
				if (strcasecmp(_returnCodeRegister, registers[i].aliases[j]) == 0) {
					reg = &registers[i];
					break;
				}
			}
			if (reg) {
				break;
			}
		}
	}
	if (!reg) {
		return false;
	}

	if (reg->width > 4) {
		return false;
	}

	if (reg->type != mCORE_REGISTER_GPR) {
		return false;
	}

	if (reg->mask != 0xFFFFFFFFU >> (4 - reg->width) * 8) {
		return false;
	}

	return true;
}

static void _headlessCallback(void* context) {
	UNUSED(context);
	if (_returnCodeRegister) {
		core->readRegister(core, _returnCodeRegister, &_exitCode);
	}
	_dispatchExiting = true;
}

#ifdef M_CORE_GBA
static void _headlessSwi16(struct ARMCore* cpu, int immediate) {
	if (immediate == _exitSwiImmediate) {
		if (_returnCodeRegister) {
			core->readRegister(core, _returnCodeRegister, &_exitCode);
		}
		_dispatchExiting = true;
		return;
	}
	_armSwi16(cpu, immediate);
}

static void _headlessSwi32(struct ARMCore* cpu, int immediate) {
	if (immediate == _exitSwiImmediate) {
		if (_returnCodeRegister) {
			core->readRegister(core, _returnCodeRegister, &_exitCode);
		}
		_dispatchExiting = true;
		return;
	}
	_armSwi32(cpu, immediate);
}
#endif

static bool _parseHeadlessOpts(struct mSubParser* parser, int option, const char* arg) {
	struct HeadlessOpts* opts = parser->opts;
	errno = 0;
	switch (option) {
	case 'S':
		return _parseSwi(arg, &opts->exitSwiImmediate);
	case 'R':
		opts->returnCodeRegister = strdup(arg);
		return true;
	case 'F':
		_maxFrames = strtoul(arg, NULL, 0);
		return true;
	case 'P':
		_pressPeriod = strtoul(arg, NULL, 0);
		return true;
	case 'D':
		_shotDir = strdup(arg);
		return true;
	case 'T':
		_traceStart = strtoul(arg, NULL, 0);
		return true;
	default:
		return false;
	}
}

static bool _parseLongHeadlessOpts(struct mSubParser* parser, const char* option, const char* arg) {
	struct HeadlessOpts* opts = parser->opts;
	if (strcmp(option, "script") == 0) {
		*StringListAppend(&opts->scripts) = strdup(arg);
		return true;
	}
#ifdef M_CORE_GBA
	if (strcmp(option, "asobi-trace") == 0) {
		opts->asobiTrace = strdup(arg);
		return true;
	}
	if (strcmp(option, "asobi-window") == 0) {
		return GBATextTraceParseWindow(arg, &opts->asobiOpts);
	}
#endif
	return false;
}

static bool _parseSwi(const char* swiStr, int* oSwi) {
	char* parseEnd;
	long swi = strtol(swiStr, &parseEnd, 0);
	if (errno || swi > UINT8_MAX || *parseEnd) {
		return false;
	}
	*oSwi = swi;
	return true;
}
