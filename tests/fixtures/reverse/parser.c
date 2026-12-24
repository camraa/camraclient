/* Two versions of a small library, for ReverseTests.cs: the second one checks a length, as a security update does.
   Build:  sh build.sh   (gcc-mingw-w64). The .dll files are committed so that the tests need no compiler. */
#include <windows.h>

static const char kMagic[] = "CAMR";
static const wchar_t kTitle[] = L"Camra test title";
__declspec(dllexport) volatile int g_errors;

static __attribute__((noinline)) int checksum(const unsigned char *p, int n)
{
    int s = 7;
    for (int i = 0; i < n; i++) s = s * 31 + p[i];
    return s;
}

static __attribute__((noinline)) void fail(const char *why)
{
    g_errors++;
    OutputDebugStringA(why);
}

__declspec(dllexport) int parse_header(const unsigned char *data, int size, unsigned char *out)
{
    unsigned char local[64];
    for (int i = 0; i < 4; i++) if (data[i] != (unsigned char)kMagic[i]) { fail("bad magic in %s"); return -1; }
    int length = data[4] | data[5] << 8;
#ifdef WITH_CHECK
    if (length > (int)sizeof local || length + 6 > size) { fail("length %d is too big for the buffer"); return -2; }
#endif
    for (int i = 0; i < length; i++) ((volatile unsigned char *)local)[i] = data[6 + i];
    for (int i = 0; i < length; i++) out[i] = ((volatile unsigned char *)local)[i] ^ 0x5A;
    return checksum(local, length);
}

#ifdef WITH_CHECK
__declspec(dllexport) int parser_version(void) { MessageBeep(0); return 2; }
#endif

__declspec(dllexport) int show(HWND w)
{
    fail("show was called");
    return MessageBoxW(w, kTitle, kTitle, MB_OK) + checksum((const unsigned char *)kTitle, sizeof kTitle);
}

BOOL WINAPI entry(HINSTANCE h, DWORD why, LPVOID r) { return why != 5 && h != r; }
