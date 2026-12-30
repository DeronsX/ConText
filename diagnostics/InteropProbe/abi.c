#include <stdint.h>
#include <string.h>
// Isolated ABI substitute on Linux. For the old declaration, write two bytes only.
int ToUnicodeEx(uint32_t key, uint32_t scan, const uint8_t *state, uint16_t *out,
                int capacity, uint32_t flags, uintptr_t layout) {
    if (!out || !state || capacity != 8 || flags != 4 || !scan) return 0;
    if (key == 0x5A) { out[0] = 0x044f; return 1; }
    if (key == 0xDF) return -1;
    if (key == 0x45) { out[0] = 0xd83d; out[1] = 0xdc4b; return 2; }
    if (key == 'V' || key == 'P' || key == 'N') {
        out[0] = (state[20] ^ (state[16] >> 7)) ? key : key + 32;
        return 1;
    }
    if (key == 0x41) { out[0] = layout == 0x419 ? 0x0444 : (state[20] ^ (state[16] >> 7)) ? 65 : 97; return 1; }
    if (key == 0x42) { for (int i=0;i<capacity;i++) out[i] = 0x410+i; return capacity; }
    return 0;
}
int GetKeyboardState(uint8_t *state) { memset(state,0,256); return 1; }
uint32_t MapVirtualKeyExW(uint32_t key, uint32_t mode, uintptr_t layout) { return 30; }
int16_t GetAsyncKeyState(int key) { return 0; }

typedef struct {
    uint32_t size, flags;
    uintptr_t active, focus, capture, menu, move, caret;
    int32_t rect[4];
} Gui;
static int scenario, calls;
void Scenario(int mode) { scenario=mode; calls=0; }
int Calls(void) { return calls; }
uintptr_t GetForegroundWindow(void) { return scenario==1 ? 901 : 900; }
uint32_t GetWindowThreadProcessId(uintptr_t hwnd, uint32_t *pid) { *pid=0xEFFFFF; return 42; }
int GetGUIThreadInfo(uint32_t tid, Gui *g) {
    if(g->size!=sizeof(Gui) || tid!=42) return 0;
    g->active=900; g->focus=scenario==2 ? 902 : 903;
    return 1;
}
uint32_t SendInput(uint32_t count, const uint8_t *input, int size) {
    ++calls;
    if (scenario >= 5) {
        const uint8_t expected[] = {8,8,8,8,8,8,17,86,86,17};
        if (size != 40 || count != sizeof(expected)) return 0;
        for (uint32_t i=0; i<count; ++i) {
            const uint8_t *p=input+i*size;
            if (p[0]!=1 || p[8]!=expected[i] || p[12]!=(i<6 ? 2*(i%2) : 2*(i>=8))) return 0;
        }
        return scenario==5 ? 7 : scenario==6 ? 8 : count;
    }
    if (size!=40 || count!=8) return 0;
    for(uint32_t i=0;i<count;++i) {
        const uint8_t *p=input+i*size;
        if(p[0]!=1 || p[8]==13 || p[24]!=0x31 || p[27]!=0x43) return 0;
        if (i<6 && p[8]!=8) return 0;
        if (i>=6 && (p[10]!=0x4f || p[11]!=0x04 || p[12]!=(i==6?4:6))) return 0;
    }
    return scenario==3 ? 1 : count;
}
