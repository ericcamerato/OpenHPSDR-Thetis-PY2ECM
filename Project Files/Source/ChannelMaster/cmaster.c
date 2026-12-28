/*  cmaster.c

This file is part of a program that implements a Software-Defined Radio.

Copyright (C) 2014-2019 Warren Pratt, NR0V

This program is free software; you can redistribute it and/or
modify it under the terms of the GNU General Public License
as published by the Free Software Foundation; either version 2
of the License, or (at your option) any later version.

This program is distributed in the hope that it will be useful,
but WITHOUT ANY WARRANTY; without even the implied warranty of
MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
GNU General Public License for more details.

You should have received a copy of the GNU General Public License
along with this program; if not, write to the Free Software
Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301, USA.

The author can be reached by email at  

warren@wpratt.com

*/

#include "cmcomm.h"

cmaster cm  = {0};
CMASTER pcm = &cm;

// Experimental private RX1 VST3 pilot. Plug-in load/unload runs on the UI
// thread; the RX callback only processes an already prepared instance.
typedef void* (__cdecl *VST3_OPEN)(const wchar_t*, const wchar_t*, double, int);
typedef int (__cdecl *VST3_PROCESS)(void*, double*, int);
typedef int (__cdecl *VST3_LATENCY)(void*);
typedef void (__cdecl *VST3_CLOSE)(void*);
typedef int (__cdecl *VST3_PARAM_COUNT)(void*);
typedef int (__cdecl *VST3_PARAM_INFO)(void*, int, wchar_t*, int, unsigned int*, int*, double*, int*);
typedef int (__cdecl *VST3_PARAM_SET)(void*, unsigned int, double);
typedef int (__cdecl *VST3_PARAM_TEXT)(void*, unsigned int, double, wchar_t*, int);
typedef int (__cdecl *VST3_EDITOR_OPEN)(void*, void*, int*, int*);
typedef void (__cdecl *VST3_EDITOR_CLOSE)(void*);
typedef int (__cdecl *VST3_STATE_SAVE)(void*, void*, int);
typedef int (__cdecl *VST3_STATE_LOAD)(void*, const void*, int);
static HMODULE vst3_bridge_module;
static VST3_OPEN vst3_open;
static VST3_PROCESS vst3_process;
static VST3_LATENCY vst3_latency;
static VST3_CLOSE vst3_close;
static VST3_PARAM_COUNT vst3_param_count;
static VST3_PARAM_INFO vst3_param_info;
static VST3_PARAM_SET vst3_param_set;
static VST3_PARAM_TEXT vst3_param_text;
static VST3_EDITOR_OPEN vst3_editor_open;
static VST3_EDITOR_CLOSE vst3_editor_close;
static VST3_STATE_SAVE vst3_state_save;
static VST3_STATE_LOAD vst3_state_load;
#define VST3_RACK_SLOTS 10
static void* vst3_rx1_effect[VST3_RACK_SLOTS];
static int vst3_rx1_rate[VST3_RACK_SLOTS];
static volatile long vst3_rx1_enabled[VST3_RACK_SLOTS];
static int vst3_rx1_order[VST3_RACK_SLOTS] = {0, 1, 2, 3, 4, 5, 6, 7, 8, 9};
static void* vst3_tx_effect[VST3_RACK_SLOTS];
static int vst3_tx_rate[VST3_RACK_SLOTS];
static volatile long vst3_tx_enabled[VST3_RACK_SLOTS];
static int vst3_tx_order[VST3_RACK_SLOTS] = {0, 1, 2, 3, 4, 5, 6, 7, 8, 9};
static volatile long vst3_radio_ready;
// Suppress only RX VST processing while transmitting. Do not change the saved
// slot enable flags: RX effects resume automatically on return to receive.
static volatile long vst3_tx_active;
static SRWLOCK vst3_control_lock = SRWLOCK_INIT;
static volatile __int64 vst3_rx1_blocks;
static volatile __int64 vst3_rx1_ticks;
static volatile __int64 vst3_rx1_errors;
static volatile __int64 vst3_tx_blocks;
static volatile __int64 vst3_tx_ticks;
static volatile __int64 vst3_tx_errors;
static LARGE_INTEGER vst3_timer_frequency;

PORT void SetVst3TxActive(int active)
{
    _InterlockedExchange(&vst3_tx_active, active ? 1 : 0);
}

PORT
void GetRx1Vst3Stats(__int64* blocks, __int64* ticks, __int64* errors, __int64* frequency)
{
	if (blocks) *blocks = _InterlockedCompareExchange64(&vst3_rx1_blocks, 0, 0);
	if (ticks) *ticks = _InterlockedCompareExchange64(&vst3_rx1_ticks, 0, 0);
	if (errors) *errors = _InterlockedCompareExchange64(&vst3_rx1_errors, 0, 0);
	if (frequency) *frequency = vst3_timer_frequency.QuadPart;
}

PORT void GetTxVst3Stats(__int64* blocks, __int64* ticks, __int64* errors, __int64* frequency)
{
    if (blocks) *blocks = _InterlockedCompareExchange64(&vst3_tx_blocks, 0, 0);
    if (ticks) *ticks = _InterlockedCompareExchange64(&vst3_tx_ticks, 0, 0);
    if (errors) *errors = _InterlockedCompareExchange64(&vst3_tx_errors, 0, 0);
    if (frequency) *frequency = vst3_timer_frequency.QuadPart;
}

PORT int GetRx1Vst3ParameterCountSlot(int slot)
{
    int result = 0;
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return 0;
    AcquireSRWLockShared(&vst3_control_lock);
    if (vst3_rx1_effect[slot] && vst3_param_count)
        result = vst3_param_count(vst3_rx1_effect[slot]);
    ReleaseSRWLockShared(&vst3_control_lock);
    return result;
}

PORT int GetRx1Vst3ParameterInfoSlot(int slot, int index, wchar_t* title, int capacity,
    unsigned int* id, int* steps, double* normalized, int* flags)
{
    int result = 0;
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return 0;
    AcquireSRWLockShared(&vst3_control_lock);
    if (vst3_rx1_effect[slot] && vst3_param_info)
        result = vst3_param_info(vst3_rx1_effect[slot], index, title, capacity,
            id, steps, normalized, flags);
    ReleaseSRWLockShared(&vst3_control_lock);
    return result;
}

PORT int SetRx1Vst3ParameterSlot(int slot, unsigned int id, double normalized)
{
    int result = 0;
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return 0;
    AcquireSRWLockShared(&vst3_control_lock);
    if (vst3_rx1_effect[slot] && vst3_param_set)
        result = vst3_param_set(vst3_rx1_effect[slot], id, normalized);
    ReleaseSRWLockShared(&vst3_control_lock);
    return result;
}

PORT int GetRx1Vst3ParameterTextSlot(int slot, unsigned int id, double normalized,
    wchar_t* text, int capacity)
{
    int result = 0;
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return 0;
    AcquireSRWLockShared(&vst3_control_lock);
    if (vst3_rx1_effect[slot] && vst3_param_text)
        result = vst3_param_text(vst3_rx1_effect[slot], id, normalized, text, capacity);
    ReleaseSRWLockShared(&vst3_control_lock);
    return result;
}

// The editor owns an extra reference in the bridge. It remains valid if the
// radio stops or the audio slot is replaced while the window is open.
PORT void* OpenRx1Vst3EditorSlot(int slot, void* parent, int* width, int* height)
{
    void* effect = 0;
    if (slot < 0 || slot >= VST3_RACK_SLOTS || !parent) return 0;
    AcquireSRWLockShared(&vst3_control_lock);
    if (vst3_rx1_effect[slot] && vst3_editor_open &&
        vst3_editor_open(vst3_rx1_effect[slot], parent, width, height) > 0)
        effect = vst3_rx1_effect[slot];
    ReleaseSRWLockShared(&vst3_control_lock);
    return effect;
}

PORT void CloseVst3Editor(void* effect)
{
    if (effect && vst3_editor_close) vst3_editor_close(effect);
}

PORT int SaveVst3SlotState(int tx, int slot, void* buffer, int capacity)
{
    int result = -1;
    int stream;
    void* effect;
    if ((tx != 0 && tx != 1) || slot < 0 || slot >= VST3_RACK_SLOTS || capacity < 0) return -1;
    AcquireSRWLockShared(&vst3_control_lock);
    if (!_InterlockedAnd(&vst3_radio_ready, 1) || !vst3_state_save) {
        ReleaseSRWLockShared(&vst3_control_lock);
        return -1;
    }
    stream = inid(tx, 0);
    EnterCriticalSection(&pcm->update[stream]);
    effect = tx ? vst3_tx_effect[slot] : vst3_rx1_effect[slot];
    if (effect) result = vst3_state_save(effect, buffer, capacity);
    LeaveCriticalSection(&pcm->update[stream]);
    ReleaseSRWLockShared(&vst3_control_lock);
    return result;
}

PORT int LoadVst3SlotState(int tx, int slot, const void* buffer, int length)
{
    int result = 0;
    int stream;
    void* effect;
    if ((tx != 0 && tx != 1) || slot < 0 || slot >= VST3_RACK_SLOTS || !buffer ||
        length < 12 || length > 2 * 1024 * 1024 + 12) return 0;
    AcquireSRWLockShared(&vst3_control_lock);
    if (!_InterlockedAnd(&vst3_radio_ready, 1) || !vst3_state_load) {
        ReleaseSRWLockShared(&vst3_control_lock);
        return 0;
    }
    stream = inid(tx, 0);
    EnterCriticalSection(&pcm->update[stream]);
    effect = tx ? vst3_tx_effect[slot] : vst3_rx1_effect[slot];
    if (effect) result = vst3_state_load(effect, buffer, length);
    LeaveCriticalSection(&pcm->update[stream]);
    ReleaseSRWLockShared(&vst3_control_lock);
    return result;
}

PORT void* OpenTxVst3EditorSlot(int slot, void* parent, int* width, int* height)
{
    void* effect = 0;
    if (slot < 0 || slot >= VST3_RACK_SLOTS || !parent) return 0;
    AcquireSRWLockShared(&vst3_control_lock);
    if (vst3_tx_effect[slot] && vst3_editor_open &&
        vst3_editor_open(vst3_tx_effect[slot], parent, width, height) > 0)
        effect = vst3_tx_effect[slot];
    ReleaseSRWLockShared(&vst3_control_lock);
    return effect;
}

PORT int GetTxVst3SlotState(int slot)
{
    int state;
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return -1;
    AcquireSRWLockShared(&vst3_control_lock);
    state = vst3_tx_effect[slot] ? (int)_InterlockedAnd(&vst3_tx_enabled[slot], 1) : -1;
    ReleaseSRWLockShared(&vst3_control_lock);
    return state;
}

PORT int SetTxVst3EnabledSlot(int slot, int enabled)
{
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return 0;
    AcquireSRWLockExclusive(&vst3_control_lock);
    if (!vst3_tx_effect[slot]) { ReleaseSRWLockExclusive(&vst3_control_lock); return 0; }
    _InterlockedExchange(&vst3_tx_enabled[slot], enabled ? 1 : 0);
    ReleaseSRWLockExclusive(&vst3_control_lock);
    return 1;
}

PORT int SwapTxVst3Order()
{
    int stream, temp;
    AcquireSRWLockExclusive(&vst3_control_lock);
    if (!_InterlockedAnd(&vst3_radio_ready, 1)) { ReleaseSRWLockExclusive(&vst3_control_lock); return -1; }
    stream = inid(1, 0);
    EnterCriticalSection(&pcm->update[stream]);
    temp = vst3_tx_order[0]; vst3_tx_order[0] = vst3_tx_order[1]; vst3_tx_order[1] = temp;
    LeaveCriticalSection(&pcm->update[stream]);
    temp = vst3_tx_order[0];
    ReleaseSRWLockExclusive(&vst3_control_lock);
    return temp;
}

PORT int GetTxVst3Order() { return vst3_tx_order[0]; }

PORT int GetTxVst3OrderAt(int stage)
{
    int slot;
    if (stage < 0 || stage >= VST3_RACK_SLOTS) return -1;
    AcquireSRWLockShared(&vst3_control_lock);
    slot = vst3_tx_order[stage];
    ReleaseSRWLockShared(&vst3_control_lock);
    return slot;
}

PORT int MoveTxVst3Order(int from, int to)
{
    int stream, slot, i;
    if (from < 0 || from >= VST3_RACK_SLOTS || to < 0 || to >= VST3_RACK_SLOTS) return -1;
    AcquireSRWLockExclusive(&vst3_control_lock);
    if (!_InterlockedAnd(&vst3_radio_ready, 1)) { ReleaseSRWLockExclusive(&vst3_control_lock); return -1; }
    stream = inid(1, 0);
    EnterCriticalSection(&pcm->update[stream]);
    slot = vst3_tx_order[from];
    if (from < to) for (i = from; i < to; i++) vst3_tx_order[i] = vst3_tx_order[i + 1];
    else for (i = from; i > to; i--) vst3_tx_order[i] = vst3_tx_order[i - 1];
    vst3_tx_order[to] = slot;
    LeaveCriticalSection(&pcm->update[stream]);
    ReleaseSRWLockExclusive(&vst3_control_lock);
    return 1;
}

PORT int GetTxVst3ParameterCountSlot(int slot)
{
    int result = 0;
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return 0;
    AcquireSRWLockShared(&vst3_control_lock);
    if (vst3_tx_effect[slot] && vst3_param_count) result = vst3_param_count(vst3_tx_effect[slot]);
    ReleaseSRWLockShared(&vst3_control_lock);
    return result;
}

PORT int GetTxVst3ParameterInfoSlot(int slot, int index, wchar_t* title, int capacity,
    unsigned int* id, int* steps, double* normalized, int* flags)
{
    int result = 0;
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return 0;
    AcquireSRWLockShared(&vst3_control_lock);
    if (vst3_tx_effect[slot] && vst3_param_info)
        result = vst3_param_info(vst3_tx_effect[slot], index, title, capacity, id, steps, normalized, flags);
    ReleaseSRWLockShared(&vst3_control_lock);
    return result;
}

PORT int SetTxVst3ParameterSlot(int slot, unsigned int id, double value)
{
    int result = 0;
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return 0;
    AcquireSRWLockShared(&vst3_control_lock);
    if (vst3_tx_effect[slot] && vst3_param_set) result = vst3_param_set(vst3_tx_effect[slot], id, value);
    ReleaseSRWLockShared(&vst3_control_lock);
    return result;
}

PORT int GetTxVst3ParameterTextSlot(int slot, unsigned int id, double value, wchar_t* text, int capacity)
{
    int result = 0;
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return 0;
    AcquireSRWLockShared(&vst3_control_lock);
    if (vst3_tx_effect[slot] && vst3_param_text)
        result = vst3_param_text(vst3_tx_effect[slot], id, value, text, capacity);
    ReleaseSRWLockShared(&vst3_control_lock);
    return result;
}

static int ensure_vst3_bridge()
{
        if (!vst3_bridge_module)
        {
			wchar_t bridge_path[MAX_PATH];
			wchar_t* filename;
			HMODULE self = GetModuleHandleW(L"ChannelMaster.dll");
            if (!self || !GetModuleFileNameW(self, bridge_path, MAX_PATH)) return 0;
			filename = wcsrchr(bridge_path, L'\\');
			if (!filename || wcscpy_s(filename + 1,
				MAX_PATH - (size_t)(filename + 1 - bridge_path),
				L"thetis_vst3_bridge.dll")) return 0;
			vst3_bridge_module = LoadLibraryW(bridge_path);
            if (!vst3_bridge_module) return 0;
            vst3_open = (VST3_OPEN)GetProcAddress(vst3_bridge_module, "ThetisVst3Open");
            vst3_process = (VST3_PROCESS)GetProcAddress(vst3_bridge_module, "ThetisVst3Process");
            vst3_latency = (VST3_LATENCY)GetProcAddress(vst3_bridge_module, "ThetisVst3Latency");
            vst3_close = (VST3_CLOSE)GetProcAddress(vst3_bridge_module, "ThetisVst3Close");
            vst3_param_count = (VST3_PARAM_COUNT)GetProcAddress(vst3_bridge_module, "ThetisVst3ParameterCount");
            vst3_param_info = (VST3_PARAM_INFO)GetProcAddress(vst3_bridge_module, "ThetisVst3ParameterInfo");
            vst3_param_set = (VST3_PARAM_SET)GetProcAddress(vst3_bridge_module, "ThetisVst3SetParameter");
            vst3_param_text = (VST3_PARAM_TEXT)GetProcAddress(vst3_bridge_module, "ThetisVst3ParameterText");
            vst3_editor_open = (VST3_EDITOR_OPEN)GetProcAddress(vst3_bridge_module, "ThetisVst3OpenEditor");
            vst3_editor_close = (VST3_EDITOR_CLOSE)GetProcAddress(vst3_bridge_module, "ThetisVst3CloseEditor");
            vst3_state_save = (VST3_STATE_SAVE)GetProcAddress(vst3_bridge_module, "ThetisVst3SaveState");
            vst3_state_load = (VST3_STATE_LOAD)GetProcAddress(vst3_bridge_module, "ThetisVst3LoadState");
			if (!vst3_open || !vst3_process || !vst3_close || !vst3_latency ||
                !vst3_param_count || !vst3_param_info || !vst3_param_set || !vst3_param_text ||
                !vst3_editor_open || !vst3_editor_close ||
                !vst3_state_save || !vst3_state_load)
			{
				FreeLibrary(vst3_bridge_module);
				vst3_bridge_module = 0;
				return 0;
			}
        }
        return 1;
}

PORT
int SetRx1Vst3EffectSlot(int slot, const wchar_t* path, const wchar_t* classId)
{
    void* next = 0;
    void* previous;
    int stream;
	int latency = 0;
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return -5;
    if (!_InterlockedAnd(&vst3_radio_ready, 1)) return -1;
    if (path && path[0])
    {
        if (!ensure_vst3_bridge()) return -2;
        next = vst3_open(path, classId, pcm->rcvr[0].ch_outrate, pcm->rcvr[0].ch_outsize);
        if (!next) return -4;
		latency = vst3_latency(next);
    }
	AcquireSRWLockExclusive(&vst3_control_lock);
	if (!_InterlockedAnd(&vst3_radio_ready, 1))
    {
        if (next) vst3_close(next);
		ReleaseSRWLockExclusive(&vst3_control_lock);
        return -1;
    }
    stream = inid(0, 0);
    EnterCriticalSection(&pcm->update[stream]);
    previous = vst3_rx1_effect[slot];
    vst3_rx1_effect[slot] = next;
    vst3_rx1_rate[slot] = next ? pcm->rcvr[0].ch_outrate : 0;
	_InterlockedExchange64(&vst3_rx1_blocks, 0);
	_InterlockedExchange64(&vst3_rx1_ticks, 0);
	_InterlockedExchange64(&vst3_rx1_errors, 0);
    _InterlockedExchange(&vst3_rx1_enabled[slot], next ? 1 : 0);
    LeaveCriticalSection(&pcm->update[stream]);
    if (previous) vst3_close(previous);
	ReleaseSRWLockExclusive(&vst3_control_lock);
	return latency;
}

PORT int SetTxVst3EffectSlot(int slot, const wchar_t* path, const wchar_t* classId)
{
    void* next = 0;
    void* previous;
    int stream, rate, size;
    int latency = 0;
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return -5;
    if (!_InterlockedAnd(&vst3_radio_ready, 1)) return -1;
    stream = inid(1, 0);
    rate = pcm->xcm_inrate[stream];
    size = pcm->xcm_insize[stream];
    if (path && path[0]) {
        if (!ensure_vst3_bridge()) return -2;
        next = vst3_open(path, classId, rate, size);
        if (!next) return -4;
        latency = vst3_latency(next);
    }
    AcquireSRWLockExclusive(&vst3_control_lock);
    if (!_InterlockedAnd(&vst3_radio_ready, 1)) {
        if (next) vst3_close(next);
        ReleaseSRWLockExclusive(&vst3_control_lock);
        return -1;
    }
    EnterCriticalSection(&pcm->update[stream]);
    previous = vst3_tx_effect[slot];
    vst3_tx_effect[slot] = next;
    vst3_tx_rate[slot] = next ? rate : 0;
    // Never put a newly loaded TX effect on air without an explicit Enable.
    _InterlockedExchange(&vst3_tx_enabled[slot], 0);
    _InterlockedExchange64(&vst3_tx_blocks, 0);
    _InterlockedExchange64(&vst3_tx_ticks, 0);
    _InterlockedExchange64(&vst3_tx_errors, 0);
    LeaveCriticalSection(&pcm->update[stream]);
    if (previous) vst3_close(previous);
    ReleaseSRWLockExclusive(&vst3_control_lock);
    return latency;
}

PORT
int SetRx1Vst3EnabledSlot(int slot, int enabled)
{
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return 0;
	AcquireSRWLockExclusive(&vst3_control_lock);
	if (!vst3_rx1_effect[slot])
	{
		ReleaseSRWLockExclusive(&vst3_control_lock);
		return 0;
	}
    _InterlockedExchange(&vst3_rx1_enabled[slot], enabled ? 1 : 0);
	ReleaseSRWLockExclusive(&vst3_control_lock);
    return 1;
}

PORT int SwapRx1Vst3Order()
{
    int stream, temp;
    AcquireSRWLockExclusive(&vst3_control_lock);
    if (!_InterlockedAnd(&vst3_radio_ready, 1)) {
        ReleaseSRWLockExclusive(&vst3_control_lock);
        return -1;
    }
    stream = inid(0, 0);
    EnterCriticalSection(&pcm->update[stream]);
    temp = vst3_rx1_order[0];
    vst3_rx1_order[0] = vst3_rx1_order[1];
    vst3_rx1_order[1] = temp;
    LeaveCriticalSection(&pcm->update[stream]);
    temp = vst3_rx1_order[0];
    ReleaseSRWLockExclusive(&vst3_control_lock);
    return temp;
}

PORT int GetRx1Vst3Order()
{
    return vst3_rx1_order[0];
}

PORT int GetRx1Vst3OrderAt(int stage)
{
    int slot;
    if (stage < 0 || stage >= VST3_RACK_SLOTS) return -1;
    AcquireSRWLockShared(&vst3_control_lock);
    slot = vst3_rx1_order[stage];
    ReleaseSRWLockShared(&vst3_control_lock);
    return slot;
}

PORT int MoveRx1Vst3Order(int from, int to)
{
    int stream, slot, i;
    if (from < 0 || from >= VST3_RACK_SLOTS || to < 0 || to >= VST3_RACK_SLOTS) return -1;
    AcquireSRWLockExclusive(&vst3_control_lock);
    if (!_InterlockedAnd(&vst3_radio_ready, 1)) { ReleaseSRWLockExclusive(&vst3_control_lock); return -1; }
    stream = inid(0, 0);
    EnterCriticalSection(&pcm->update[stream]);
    slot = vst3_rx1_order[from];
    if (from < to) for (i = from; i < to; i++) vst3_rx1_order[i] = vst3_rx1_order[i + 1];
    else for (i = from; i > to; i--) vst3_rx1_order[i] = vst3_rx1_order[i - 1];
    vst3_rx1_order[to] = slot;
    LeaveCriticalSection(&pcm->update[stream]);
    ReleaseSRWLockExclusive(&vst3_control_lock);
    return 1;
}

PORT int GetRx1Vst3SlotState(int slot)
{
    int state;
    if (slot < 0 || slot >= VST3_RACK_SLOTS) return -1;
    AcquireSRWLockShared(&vst3_control_lock);
    state = vst3_rx1_effect[slot] ?
        (int)_InterlockedAnd(&vst3_rx1_enabled[slot], 1) : -1;
    ReleaseSRWLockShared(&vst3_control_lock);
    return state;
}

// standard receiver
void create_rcvr()
{
	int i, j, rc;
	for (i = 0; i < pcm->cmRCVR; i++)
	{
		int in_id = inid (0, i);
		// audio buffer, one per subreceiver
		for (j = 0; j < pcm->cmSubRCVR; j++)
			pcm->rcvr[i].audio[j] = (double *) malloc0 (getbuffsize (pcm->cmMAXAudioRate) * sizeof (complex));
		// noise blanker
		pcm->rcvr[i].panb = create_anb (
			0,									// run
			pcm->xcm_insize[in_id],				// buffsize
			pcm->in[in_id],						// input buffer
			pcm->in[in_id],						// output buffer
			pcm->xcm_inrate[in_id],				// sample rate
			0.0001,								// tau
			0.0001,								// hangtime
			0.0001,								// advtime
			0.05,								// backtau
			30.0);								// threshold
		// noise blanker II
		pcm->rcvr[i].pnob = create_nob (
			0,									// run
			pcm->xcm_insize[in_id],				// buffsize
			pcm->in[in_id],						// input buffer
			pcm->in[in_id],						// output buffer
			pcm->xcm_inrate[in_id],				// sample rate
			0,									// mode
			0.0001,								// advslewtime
			0.0001,								// advtime
			0.0001,								// hangslewtime
			0.0001,								// hangtime
			0.025,								// max_imp_seq_time
			0.05,								// backtau
			30.0);								// threshold
		// dsp channel, one per subreceiver
		for (j = 0; j < pcm->cmSubRCVR; j++)
		{
			OpenChannel(
			chid (in_id, j),					// channel number
			pcm->xcm_insize[in_id],				// input buffer size
			4096,								// dsp buffer size
			pcm->xcm_inrate[in_id],				// input sample rate
			48000,								// dsp sample rate
			pcm->rcvr[i].ch_outrate,			// output sample rate
			0,									// channel type
			0,									// initial state
			0.010,								// tdelayup
			0.025,								// tslewup
			0.000,								// tdelaydown
			0.010,								// tslewdown
			1);									// block until output available
		}
		// displays
		//if (i == 0)
			//XCreateAnalyzer(i, &rc, 262144, 1, 3, "");	// sized for stitch = 3
		//else
			XCreateAnalyzer(i, &rc, 262144, 1, 1, "");
	}
	
}

void destroy_rcvr()
{
	int i, j;
	for (i = 0; i < pcm->cmRCVR; i++)
	{
		DestroyAnalyzer(i);
		for (j = 0; j < pcm->cmSubRCVR; j++)
		{
			SetChannelState (chid (inid (0, i), j), 0, 1);
			CloseChannel (chid (inid (0, i), j));
		}
		destroy_nob (pcm->rcvr[i].pnob);
		destroy_anb (pcm->rcvr[i].panb);
		for (j = 0; j < pcm->cmSubRCVR; j++)
			_aligned_free (pcm->rcvr[i].audio[j]);
	}
}

// standard transmitter
void create_xmtr()
{
	int i, j, rc;
	int avoxmix_inrates[cmMAXrcvr * cmMAXSubRcvr];	// anti-vox mixer inrates
	for (i = 0; i < pcm->cmRCVR; i++)
			for (j = 0; j < pcm->cmSubRCVR; j++)
				avoxmix_inrates[pcm->cmSubRCVR * i + j] = pcm->rcvr[i].ch_outrate;	
	for (i = 0; i < pcm->cmXMTR; i++)
	{
		int in_id = inid (1, i);

		// out[0] is transmitter output buffer
		// out[1] is needed for EER
		// out[2] is used for sidetone-out
		for (j = 0; j < 3; j++)
			pcm->xmtr[i].out[j] = (double *) malloc0 (getbuffsize (pcm->cmMAXTxOutRate) * sizeof (complex));

		// dexp - vox
		create_dexp (
			i,									// transmitter id, txid
			0,									// dexp initially set to OFF
			pcm->xcm_insize[in_id],				// input buffer size
			pcm->in[in_id],						// input buffer
			pcm->in[in_id],						// output buffer 
			pcm->xcm_inrate[in_id],				// sample-rate 
			0.01,								// detector smoothing time-constant 
			0.025,								// attack time 
			0.100,								// release time 
			1.000,								// hold time
			4.000,								// expansion ratio 
			0.750,								// hysteresis ratio
			0.050,								// attack threshold 
			256,								// 256 taps for side-channel filter
			0,									// BH-4 window for side-channel filter
			1000.0,								// low-cut for side-channel filter
			2000.0,								// high-cut for side-channel filter 
			0,									// side-channel filter initially set to OFF
			1,									// VOX initially set to ON
			1,									// audio delay initially set to ON
			0.060,								// audio delay set to 60ms
			pcm->xmtr[i].pushvox,				// pointer to VOX callback
			0,									// anti-vox 'run' flag
			pcm->audio_outsize,					// anti-vox data buffer size (complex samples)
			pcm->audio_outrate,					// anti-vox data sample-rate
			0.01,								// anti-vox gain
			0.01);								// anti-vox smoothing time-constant
		// anti-vox mixer
		pcm->xmtr[i].pavoxmix = (AAMIX) create_aamix (
			-1,									// no id, return a pointer
			i,									// outbound id to use when calling dexp-vox
			pcm->audio_outsize,					// aamix ring_insize (after aamix resamplers)
			pcm->audio_outsize,					// outsize (use audio size)
			pcm->cmRCVR * pcm->cmSubRCVR,		// maximum number of inputs
			0,									// 'active' inputs (data must flow for each)
			(1<<(pcm->cmRCVR*pcm->cmSubRCVR))-1,// inputs to currently mix ('what' variable)
			1.0,								// volume
			4096,								// ring buffer size
			avoxmix_inrates,					// sample rates of input streams
			pcm->audio_outrate,					// audio output sample rate (use audio rate)
			SendAntiVOXData,					// pointer to call sending output to Anti-VOX
			0.000,								// tdelayup
			0.000,								// tslewup
			0.000,								// tdelaydown
			0.000);								// tslewdown
		// dsp channel
		OpenChannel(
			chid (in_id, 0),					// channel number
			pcm->xcm_insize[in_id],				// input buffer size
			4096,								// dsp buffer size
			pcm->xcm_inrate[in_id],				// input sample rate
			96000,								// dsp sample rate
			pcm->xmtr[i].ch_outrate,			// output sample rate
			1,									// channel type
			0,									// initial state
			0.000,								// tdelayup
			0.010,								// tslewup
			0.000,								// tdelaydown
			0.010,								// tslewdown
			1);									// block until output is available
		// display
		XCreateAnalyzer (
			in_id, 
			&rc, 
			262144, 
			1, 
			1, 
			"");
		// Penelope gain
		pcm->xmtr[i].pgain = create_txgain(
			0,									// run fixed gain (Penelope)
			0,									// run protection gain for external amplifier
			pcm->xmtr[i].ch_outsize,			// size
			pcm->xmtr[i].out[0],				// in
			pcm->xmtr[i].out[0],				// out
			1.0,								// Igain (for fixed gain)
			1.0,								// Qgain (for fixed gain)
			0,									// ain4Value
			50);								// ADC Supply = 5.0V

		// eer
		pcm->xmtr[i].peer = create_eer (
			0,									// run
			pcm->xmtr[i].ch_outsize,			// size
			pcm->xmtr[i].out[0],				// in
			pcm->xmtr[i].out[0],				// out
			pcm->xmtr[i].out[1],				// outM
			pcm->xmtr[i].ch_outrate,			// sample rate
			1.0,								// mgain
			1.0,								// pgain
			0,									// rundelays
			0.0,								// mdelay
			0.0,								// pdelay
			1);									// amiq
		// interleave (for eer)
		pcm->xmtr[i].pilv = create_ilv(
			0,									// run
			1,									// id to use in Outbound call
			pcm->xmtr[i].ch_outsize,			// input buffer size
			2,									// maximum number of inputs
			3,									// which streams to interleave, one bit per stream
			pcm->OutboundTx);					// function to call with Outbound data

		// sidetone
		create_sidetone(
			i,									// id
			1,									// run_sidetone
			0,									// run_tx
			pcm->xmtr[i].ch_outrate,			// rate
			pcm->xmtr[i].ch_outsize,			// size
			pcm->xmtr[i].out[0],				// *in
			pcm->xmtr[i].out[2],				// *out_sidetone
			pcm->xmtr[i].out[0],				// *out_tx
			0,									// tx IQ_polarity
			400.0,								// pitch
			1.0,								// volume_sidetone
			1.0,								// volume_tx
			20,									// wpm
			0,									// raised-cosine edge
			0.005);								// edge length
		// keySidetone(0, 1);					// for testing only
	}
}

void destroy_xmtr()
{
	int i, j;
	for (i = 0; i < pcm->cmXMTR; i++)
	{
		destroy_sidetone(i);
		destroy_ilv (pcm->xmtr[i].pilv);
		destroy_eer (pcm->xmtr[i].peer);
		destroy_txgain (pcm->xmtr[i].pgain);
		DestroyAnalyzer (inid (1, i));
		SetChannelState (chid (inid (1, i), 0), 0, 1);
		CloseChannel (chid (inid (1, i), 0));
		destroy_aamix ((void *)(pcm->xmtr[i].pavoxmix), -1);
		destroy_dexp (i);
		for (j = 0; j < 3; j++)
			_aligned_free (pcm->xmtr[i].out[j]);
	}
}

void create_cmaster()
{
	int i, j;
	for (i = 0; i < pcm->cmSTREAM; i++)
	{
		InitializeCriticalSectionAndSpinCount(&pcm->update[i], 2500);	// 'update' critical section
		create_cmbuffs(													// input ring buffer
			i,															// stream number
			1,															// 'accept' data
			pcm->cmMAXInbound[i],										// maximum input size
			getbuffsize (pcm->cmMAXInRate),								// maximum output size
			pcm->xcm_insize[i]);										// ring outsize = xcmaster() insize	
		pcm->in[i] = (double *) malloc0 (getbuffsize (pcm->cmMAXInRate) * sizeof (complex));// input buffer
	}
	create_rcvr();														// standard receiver
	create_xmtr();														// standard transmitter
	{																	// audio mixer
		int active = 0;													// no inputs active initially
		int what = (1 << (pcm->cmRCVR * pcm->cmSubRCVR + pcm->cmXMTR)) - 1;	// mix all
		for (i = 0; i < pcm->cmRCVR; i++)
			for (j = 0; j < pcm->cmSubRCVR; j++)
				pcm->aamix_inrates[pcm->cmSubRCVR * i + j] = pcm->rcvr[i].ch_outrate;
		for (i = 0; i < pcm->cmXMTR; i++)
			pcm->aamix_inrates[pcm->cmRCVR * pcm->cmSubRCVR + i] = pcm->xmtr[i].ch_outrate;
		create_aamix (
			0,															// aamix id
			0,															// id to use in Outbound call
			pcm->audio_outsize,											// aamix ring_insize
			pcm->audio_outsize,											// outsize
			pcm->cmRCVR * pcm->cmSubRCVR + pcm->cmXMTR,					// number of inputs
			active,														// active inputs
			what,														// inputs to currently mix
			1.0,														// volume
			4096,														// ring buffer size
			pcm->aamix_inrates,											// sample rates of input streams
			pcm->audio_outrate,											// audio output sample rate
			pcm->OutboundRx,											// pointer to Outbound() call
			0.000,														// tdelayup
			0.010,														// tslewup
			0.000,														// tdelaydown
			0.010);														// tslewdown
	}
	create_cmasio();
	create_router(0);
	pcm->panalalloc = (ANALYZERS)create_analyzer_alloc(32, 40);
	QueryPerformanceFrequency(&vst3_timer_frequency);
	AcquireSRWLockExclusive(&vst3_control_lock);
	_InterlockedExchange(&vst3_radio_ready, 1);
	ReleaseSRWLockExclusive(&vst3_control_lock);
	// alloc_analyzer(1, 0, 262144);
	// alloc_analyzer(1, 0, 16384);
}

void destroy_cmaster()
{
	int i;
	void* effect;
	AcquireSRWLockExclusive(&vst3_control_lock);
	_InterlockedExchange(&vst3_radio_ready, 0);
	for (i = 0; i < VST3_RACK_SLOTS; i++) {
		_InterlockedExchange(&vst3_rx1_enabled[i], 0);
		effect = vst3_rx1_effect[i];
		vst3_rx1_effect[i] = 0;
		vst3_rx1_rate[i] = 0;
		if (effect && vst3_close) vst3_close(effect);
		_InterlockedExchange(&vst3_tx_enabled[i], 0);
		effect = vst3_tx_effect[i];
		vst3_tx_effect[i] = 0;
		vst3_tx_rate[i] = 0;
		if (effect && vst3_close) vst3_close(effect);
	}
	ReleaseSRWLockExclusive(&vst3_control_lock);
	destroy_analyzer_alloc();
	destroy_router(0, 0);
	destroy_cmasio();
	destroy_aamix  (0, 0);
	destroy_xmtr();
	destroy_rcvr();
	for (i = 0; i < pcm->cmSTREAM; i++)
	{
		DeleteCriticalSection (&pcm->update[i]);
		destroy_cmbuffs (i);
		_aligned_free (pcm->in[i]);
	}
}

PORT
void xcmaster (int stream)
{
	int error;
	EnterCriticalSection (&pcm->update[stream]);
	switch (stype (stream))
	{
	int rx, tx, j, k, disp;

	case 0:  // standard receiver
		rx = rxid (stream);
		xpipe (stream, 0, pcm->in);
		xanb (pcm->rcvr[rx].panb);																// nb
		xnob (pcm->rcvr[rx].pnob);																// nb2
		Spectrum0 (_InterlockedAnd (&pcm->rcvr[rx].run_pan, 0xffffffff), rx, 0, 0,				// panadapter 
			pcm->in[stream]);

		for (j = 0; j < pcm->panalalloc->m_analyzers; j++)										// additional analyzers
		{
			disp = pcm->panalalloc->disp[j];
			if (disp >= 0 && pcm->panalalloc->stream[j] == stream)
				Spectrum0 ( _InterlockedAnd (&pcm->panalalloc->run[j],   0xffffffff)
					   && (!_InterlockedAnd (&pcm->panalalloc->stype[j], 0xffffffff)),
					   disp, 0, 0, pcm->in[stream]);
		}

		for (j = 0; j < pcm->cmSubRCVR; j++)
			fexchange0 (chid (stream, j), pcm->in[stream], pcm->rcvr[rx].audio[j], &error);		// dsp
		if (rx == 0 && vst3_process && !_InterlockedAnd(&vst3_tx_active, 1))
		{
			int stage;
			for (stage = 0; stage < VST3_RACK_SLOTS; stage++)
			{
				int slot = vst3_rx1_order[stage];
				if (vst3_rx1_effect[slot] &&
					_InterlockedAnd(&vst3_rx1_enabled[slot], 1) &&
					vst3_rx1_rate[slot] == pcm->rcvr[0].ch_outrate)
				{
					LARGE_INTEGER started, finished;
					int result;
					QueryPerformanceCounter(&started);
					result = vst3_process(vst3_rx1_effect[slot],
						pcm->rcvr[0].audio[0], pcm->rcvr[0].ch_outsize);
					QueryPerformanceCounter(&finished);
					if (result > 0)
					{
						_InterlockedIncrement64(&vst3_rx1_blocks);
						_InterlockedExchangeAdd64(&vst3_rx1_ticks,
							finished.QuadPart - started.QuadPart);
					}
					else if (result < 0)
					{
						_InterlockedIncrement64(&vst3_rx1_errors);
						_InterlockedExchange(&vst3_rx1_enabled[slot], 0);
					}
				}
			}
		}
		xpipe (stream, 1, pcm->rcvr[rx].audio);
		for (j = 0; j < pcm->cmSubRCVR; j++)
		{
			xMixAudio (0, 0, chid (stream, j), pcm->rcvr[rx].audio[j]);							// mix audio
			for (k = 0; k < pcm->cmXMTR; k++)
				xMixAudio (pcm->xmtr[k].pavoxmix, -1, chid (stream, j), pcm->rcvr[rx].audio[j]);// send audio to anti-vox mixer(s)
		}
		// if (rx == 0) WriteAudio(30.0, 48000, 64, pcm->rcvr[0].audio[0], 3);
		break;

	case 1:  // standard transmitter
		tx = txid (stream);
		asioIN(pcm->in[stream]);
		if (_InterlockedAnd (&pcm->xmtr[tx].use_tci_audio, 1))									// from tci tx audio, service asio above so we still get other rx output, but override with tci if needed
		{
			if (pcm->InboundTCITxAudio)
				(*pcm->InboundTCITxAudio)(pcm->xcm_insize[stream], pcm->in[stream]);
			else
				memset (pcm->in[stream], 0, pcm->xcm_insize[stream] * sizeof (complex));
		}
		xpipe (stream, 0, pcm->in);
		// Process microphone audio before DEXP/VOX and the transmitter DSP.
		// The post-DSP output is IQ and must never be sent through an audio VST.
		// Keep the TX rack processing/warm as in the approved preview. Only the
		// RX rack is suspended during TX, avoiding a cold first PTT block.
		if (tx == 0 && vst3_process)
		{
			int stage;
			for (stage = 0; stage < VST3_RACK_SLOTS; stage++)
			{
				int slot = vst3_tx_order[stage];
				if (vst3_tx_effect[slot] &&
					_InterlockedAnd(&vst3_tx_enabled[slot], 1) &&
					vst3_tx_rate[slot] == pcm->xcm_inrate[stream])
				{
					LARGE_INTEGER started, finished;
					int result;
					QueryPerformanceCounter(&started);
					result = vst3_process(vst3_tx_effect[slot],
						pcm->in[stream], pcm->xcm_insize[stream]);
					QueryPerformanceCounter(&finished);
					if (result > 0) {
						_InterlockedIncrement64(&vst3_tx_blocks);
						_InterlockedExchangeAdd64(&vst3_tx_ticks, finished.QuadPart - started.QuadPart);
					} else if (result < 0) {
						_InterlockedIncrement64(&vst3_tx_errors);
						_InterlockedExchange(&vst3_tx_enabled[slot], 0);
					}
				}
			}
		}
		xdexp (tx);																				// vox-dexp
		fexchange0 (chid (stream, 0), pcm->in[stream], pcm->xmtr[tx].out[0], &error);			// dsp
		// WriteAudio(10.0, pcm->xmtr[tx].ch_outrate, pcm->xmtr[tx].ch_outsize, pcm->xmtr[tx].out[0], 3);
		xsidetone(tx);
		xpipe (stream, 1, pcm->xmtr[tx].out);
		// Spectrum0 (1, stream, 0, 0, pcm->xmtr[tx].out[0]);									// panadapter
		xMixAudio (0, 0, chid (stream, 0), pcm->xmtr[tx].out[2]);								// mix monitor audio
		xtxgain (pcm->xmtr[tx].pgain);															// Gain for Penelope & amp_protect
		xeer (pcm->xmtr[tx].peer);																// EER transmission
		xilv(pcm->xmtr[tx].pilv, pcm->xmtr[tx].out);											// interleave EER, call Outbound()
		break;

	case 2:  // special 0, stitched upper panadapter
		xpipe (stream, 0, pcm->in);
		break;
	}
	LeaveCriticalSection (&pcm->update[stream]);
}

PORT
void SendpOutboundRx (void (*Outbound)(int id, int nsamples, double* buff))
{
	pcm->OutboundRx = Outbound;
	SetAAudioMixOutputPointer (0, 0, pcm->OutboundRx);
}

PORT
void SendpOutboundTx(void (*Outbound)(int id, int nsamples, double* buff))
{
	pcm->OutboundTx = Outbound;
	SetILVOutputPointer(0, pcm->OutboundTx);
}

//tci
PORT
void SendpOutboundTCIRxIQ (void (*Outbound)(int id, int nsamples, double* buff))
{
	pcm->OutboundTCIRxIQ = Outbound;
}

PORT
void SendpOutboundCwRxAudio (void (*Outbound)(int nsamples, double* buff))
{
	pcm->OutboundCwRxAudio = Outbound;
}

PORT
void SetCwRxAudioRun (int active)
{
	_InterlockedExchange(&pcm->cw_rx_audio_run, active ? 1 : 0);
}

PORT
void SendpInboundTCITxAudio (void (*Inbound)(int nsamples, double* buff))
{
	pcm->InboundTCITxAudio = Inbound;
}

PORT
void SetRXTCIRun (int active)
{
	_InterlockedExchange (&pcm->tci_rx_out_run, active);
}

PORT
void SetTXTCIAudioRun (int txid, int active)
{
	_InterlockedExchange (&pcm->xmtr[txid].use_tci_audio, active);
}
//end tci

PORT
void SetRunPanadapter (int id, int run)
{
	_InterlockedExchange (&pcm->rcvr[id].run_pan, run);
}

PORT
void SetXcmInrate (int in_id, int rate)	// 2014-12-18:  called for streams 0, 1, 3, 4 (RX).  Stream 2 (TX) called in CMCreateCMaster().
{
	int i, rx, tx, sp0;
	EnterCriticalSection (&pcm->update[in_id]);
	if (pcm->xcm_inrate[in_id] != rate)
	{
		pcm->xcm_inrate[in_id] = rate;
		pcm->xcm_insize[in_id] = getbuffsize (rate);
		SetCMRingOutsize(in_id, pcm->xcm_insize[in_id]);
		switch (stype (in_id))
		{
		case 0:  // receiver
			rx = rxid (in_id);
			SetRCVRANBBuffsize (0, rx, pcm->xcm_insize[in_id]);					// set anb input size
			SetRCVRANBSamplerate (0, rx, rate);									// set anb input rate
			SetRCVRNOBBuffsize (0, rx, pcm->xcm_insize[in_id]);					// set nob input size
			SetRCVRNOBSamplerate (0, rx, rate);									// set nob input rate
			// set display (currently in C#)
			for (i = 0; i < pcm->cmSubRCVR; i++)
			{
				SetInputSamplerate (chid (in_id, i), rate);						// dsp channel input rate
				SetInputBuffsize (chid (in_id, i), pcm->xcm_insize[in_id]);		// dsp channel input size
			}
			// PIPE - set wave player (leave in C# since player is there)
			// PIPE - set wave recorder (leave in C# since player is there)
			if (rx == 0) SetSiphonInsize (rx, pcm->xcm_insize[in_id]);			// PIPE - set siphon for phase2 display, RX1 only
			SetIVACiqSizeAndRate (rx, pcm->xcm_insize[in_id], pcm->xcm_inrate[in_id]);	// PIPE - set vacOUT size and rate for IQ data
			break;
		case 1:  // transmitter
			tx = txid (in_id);
			SetInputSamplerate (chid (in_id, 0), rate);							// dsp channel input rate
			SetInputBuffsize (chid (in_id, 0), pcm->xcm_insize[in_id]);			// dsp channel input size
			//SetTXAVoxSize (tx, pcm->xcm_insize[in_id]);							// VOX size
			SetDEXPSize (tx, pcm->xcm_insize[in_id]);							// vox-dexp size
			SetDEXPRate (tx, rate);												// vox-dexp rate
			// PIPE - set wave player, rcvr0 (leave in C# since player is there)
			// PIPE - set wave player, rcvr1 (leave in C# since player is there)
			// PIPE - set wave recorder, rcvr0 (leave in C# since recorder is there)
			// PIPE - set wave recorder, rcvr1 (leave in C# since recorder is there)
			SetIVACmicSize (0, pcm->xcm_insize[in_id]);							// PIPE - set vacIN0 input size
			SetIVACmicRate (0, rate);											// PIPE - set vacIN0 input rate
			SetIVACmicSize (1, pcm->xcm_insize[in_id]);							// PIPE - set vacIN1 input size
			SetIVACmicRate (1, rate);											// PIPE - set vacIN1 input rate
			break;
		case 2:	// special0 for stitched rx display
			sp0 = sp0id (in_id);
			SetRCVRANBBuffsize (2, sp0, pcm->xcm_insize[in_id]);				// PIPE - set anb input size
			SetRCVRANBSamplerate (2, sp0, rate);								// PIPE - set anb input rate
			SetRCVRNOBBuffsize (2, sp0, pcm->xcm_insize[in_id]);				// PIPE - set nob input size
			SetRCVRNOBSamplerate (2, sp0, rate);								// PIPE - set nob input rate
			break;
		}
	}
	LeaveCriticalSection (&pcm->update[in_id]);
}

PORT
void SetCMAudioOutrate (int in_id, int rate)		// 2014-11-24:  NOT called by console because this is fixed at 48K by the
{													//   protocol and that is the default rate being set at creation.
	EnterCriticalSection (&pcm->update[in_id]);
	pcm->audio_outrate = rate;
	pcm->audio_outsize = getbuffsize (rate);
	SetAAudioOutRate     (0, 0, pcm->audio_outrate);
	SetAAudioRingInsize  (0, 0, pcm->audio_outsize);
	SetAAudioRingOutsize (0, 0, pcm->audio_outsize);
	LeaveCriticalSection (&pcm->update[in_id]);
}

PORT
void SetRcvrChannelOutrate (int rcvr_id, int rate, int state)	// 2014-12-18:  NOT called by console as values are set at creation and
{																//   not changed.
	int j;
	int in_id = inid (0, rcvr_id);
	int mix_in_id;
	EnterCriticalSection (&pcm->update[in_id]);
	pcm->rcvr[rcvr_id].ch_outrate = rate;
	pcm->rcvr[rcvr_id].ch_outsize = getbuffsize (rate);
	for (j = 0; j < pcm->cmSubRCVR; j++)
	{
		SetOutputSamplerate(chid(in_id, j), rate);							// set DSP Channel output rate (sets size too)
		mix_in_id = mixinid (in_id, j);										// set audio mixer
		SetAAudioMixState (0, 0, mix_in_id, 0);								//	.Make this stream INACTIVE in AAMixer
		SetAAudioStreamRate (0, 0, mix_in_id, rate);						//	.Set Mixer input rate (sets size too)
		SetAAudioMixState (0, 0, mix_in_id, state);							//	.Conditionally make this stream ACTIVE in AAMixer
	}
	SetIVACaudioRate (rcvr_id, rate);
	SetIVACaudioSize (rcvr_id, pcm->rcvr[rcvr_id].ch_outsize);
	SetTCIRxAudioRate (rcvr_id, rate);
	SetTCIRxAudioSize (rcvr_id, pcm->rcvr[rcvr_id].ch_outsize);
	// PIPE - set Scope, PSDR RX1 Only (leave in C# since scope is there)
	// PIPE - set wave recorder, rcvr0 (leave in C# since recorder is there)
	// PIPE - set wave recorder, rcvr1 (leave in C# since recorder is there) 
	LeaveCriticalSection (&pcm->update[in_id]);
}

PORT
void SetXmtrChannelOutrate (int xmtr_id, int rate, int state)	// 2014-11-24:  Called by console when TX rate is set
{
	int in_id = inid (1, xmtr_id);
	int mix_in_id = mixinid (inid (1, xmtr_id), 0);
	int size = getbuffsize (rate);
	int i;
	EnterCriticalSection (&pcm->update[in_id]);
	pcm->xmtr[xmtr_id].ch_outrate = rate;									// channel out_rate
	pcm->xmtr[xmtr_id].ch_outsize = size;									// channel out_size
	SetOutputSamplerate(chid(in_id, 0), rate);								// set DSP Channel output rate (sets size too)
	// set TX display (currently in C#)
	setSidetoneRate(xmtr_id, rate);
	setSidetoneSize(xmtr_id, size);
																			// set audio mixer
	SetAAudioMixState (0, 0, mix_in_id, 0);									//	.Make this stream INACTIVE in AAMixer
	SetAAudioStreamRate (0, 0, mix_in_id, rate);							//	.Set Mixer input rate (sets size too)
	SetAAudioMixState (0, 0, mix_in_id, state);								//	.Conditionally make this stream ACTIVE in AAMixer
																			//
	SetTXGainSize(pcm->xmtr[xmtr_id].pgain, size);							// set size for Penelope Gain Block
	pSetEERSamplerate(pcm->xmtr[xmtr_id].peer, rate);						// set rate for EER
	pSetEERSize(pcm->xmtr[xmtr_id].peer, size);								// set size for EER
	pSetILVInsize(pcm->xmtr[xmtr_id].pilv, size);							// set size for Interleave & output
	// PIPE - set Scope (leave in C# since scope is there)
	SetIVACtxmonRate (0, rate);												// set vacOUT0 rate for tx monitor
	SetIVACtxmonSize (0, size);												// set vacOUT0 size for tx monitor
	SetIVACtxmonRate (1, rate);												// set vacOUT1 rate for tx monitor
	SetIVACtxmonSize (1, size);												// set vacOUT1 size for tx monitor
	for (i = 0; i < pcm->cmRCVR; i++)
		SetTCITxMonitorRate (i, rate);
	// PIPE - set Wave Recorder (leave in C# since recorder is there)
	LeaveCriticalSection (&pcm->update[in_id]);
}

PORT
void SetAntiVOXSourceStates (int txid, int streams, int states)
{
	void* a = (void *)pcm->xmtr[txid].pavoxmix;
	SetAAudioMixStates (a, -1, streams, states);
}

PORT
void SetAntiVOXSourceWhat (int txid, int stream, int state)
{
	void* a = (void *)pcm->xmtr[txid].pavoxmix;
	SetAAudioMixWhat (a, -1, stream, state);
}
