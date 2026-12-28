/* Calls the external functions and procedures of EES (.DLF, .DLP, .FDL, .DLL) for LibreSolvE.
 *
 * A Windows DLL can only be loaded by a Windows program of the same kind, and EES's are 32-bit. LibreSolvE starts this small
 * program, directly on Windows and through Wine elsewhere, and talks to it through its standard input and output.
 * Everything is little endian. A request is: what (1 load, 2 call), then
 *   load: path (length in characters, UTF-16)
 *         -> 0 and three texts: the names of the functions, linked-list procedures and array procedures; or 1 and a text
 *   call: DLL number, kind (1 DLF, 2 DLP, 3 FDL), name, text, mode, number of inputs, inputs, number of outputs
 *         -> 0, mode, text, outputs; or 1 and a text
 * Texts are a length and bytes. build.sh makes the 32-bit and 64-bit programs.
 */
#include <windows.h>
#include <string.h>
#include <stdint.h>
#include <float.h>
#include <io.h>
#include <fcntl.h>

#define MAX_VALUES 5000
#define TEXT_SIZE 4096 /* a routine may fill 255; more room catches those that write further */

typedef struct Rec { double value; struct Rec *next; } Rec;
typedef double (__stdcall *Dlf)(char *s, int *mode, Rec *in);

static HANDLE from, to;
static HMODULE dlls[256];
static WCHAR *folders[256];
static int dllCount;
static Rec in[MAX_VALUES], out[MAX_VALUES];
static double inputs[MAX_VALUES], outputs[MAX_VALUES];
static char text[TEXT_SIZE];

static void get(void *p, DWORD n)
{
    char *at = p;
    while (n > 0) {
        DWORD got = 0;
        if (!ReadFile(from, at, n, &got, NULL) || got == 0) ExitProcess(0); /* LibreSolvE has gone */
        at += got; n -= got;
    }
}
static int32_t getInt(void) { int32_t v; get(&v, 4); return v; }
static void getText(char *s, int size)
{
    int32_t n = getInt();
    if (n < 0 || n >= size) ExitProcess(2);
    get(s, n);
    s[n] = 0;
}

static char *reply; static int replySize, replyUsed;
static void put(const void *p, int n)
{
    if (replyUsed + n > replySize) {
        replySize = 2 * (replyUsed + n) + 4096;
        reply = reply ? HeapReAlloc(GetProcessHeap(), 0, reply, replySize) : HeapAlloc(GetProcessHeap(), 0, replySize);
        if (!reply) ExitProcess(3);
    }
    memcpy(reply + replyUsed, p, n);
    replyUsed += n;
}
static void putInt(int32_t v) { put(&v, 4); }
static void putText(const char *s) { int n = (int)strlen(s); putInt(n); put(s, n); }
static void answer(void)
{
    int at = 0;
    while (at < replyUsed) {
        DWORD done = 0;
        if (!WriteFile(to, reply + at, replyUsed - at, &done, NULL)) ExitProcess(0);
        at += done;
    }
    replyUsed = 0;
}
static void fail(const char *why) { replyUsed = 0; putInt(1); putText(why); }

/* ------------------------------------------------------------------ calling */

/* An error inside a routine, such as a division by zero, ends the call and not this program. */
static intptr_t back[5]; /* for the setjmp of the compiler: longjmp of Windows walks back over the stack, which a faulty routine may have spoilt */
static volatile int calling;
static DWORD error;

static void escape(void) { __builtin_longjmp((void **)back, 1); }

static LONG WINAPI onError(EXCEPTION_POINTERS *e)
{
    if (!calling) return EXCEPTION_EXECUTE_HANDLER;
    calling = 0;
    error = e->ExceptionRecord->ExceptionCode;
#ifdef _WIN64
    e->ContextRecord->Rip = (DWORD64)escape;
    e->ContextRecord->Rsp = (e->ContextRecord->Rsp & ~(DWORD64)15) - 8 - 256;
#else
    e->ContextRecord->Eip = (DWORD)escape;
    e->ContextRecord->Esp -= 256;
    e->ContextRecord->FloatSave.StatusWord &= ~0xFF; /* or the next floating point instruction fails again */
    e->ContextRecord->FloatSave.ControlWord |= 0x3F;
    e->ContextRecord->FloatSave.TagWord = 0xFFFF;
#endif
    return EXCEPTION_CONTINUE_EXECUTION;
}

static const char *nameOf(DWORD code)
{
    static char other[40];
    switch (code) {
        case EXCEPTION_ACCESS_VIOLATION: return "it used memory that is not its own";
        case EXCEPTION_STACK_OVERFLOW: return "it ran out of stack";
        case EXCEPTION_FLT_DIVIDE_BY_ZERO: case EXCEPTION_INT_DIVIDE_BY_ZERO: return "division by zero";
        case EXCEPTION_FLT_OVERFLOW: return "a number became too large";
        case EXCEPTION_FLT_INVALID_OPERATION: return "invalid operation, such as the root or logarithm of a negative number";
        case 0x0EEDFADE: return "an error in its Delphi code";
        default: wsprintfA(other, "error %08lX", (unsigned long)code); return other;
    }
}

#ifndef _WIN64
/* Calls with any number of 4-byte arguments. The stack is put back whether the routine cleans it up (stdcall) or not (cdecl). */
static double call(FARPROC f, const void **args, int count, int returnsNumber)
{
    double result = 0;
    int pad = -4 * count & 15; /* the stack is aligned to 16 bytes where the call is made */
    __asm__ volatile (
        "movl %%esp, %%edi\n\t"
        "andl $-16, %%esp\n\t"
        "subl %%edx, %%esp\n"
        "1:\n\t"
        "decl %%ecx\n\t"
        "js 2f\n\t"
        "pushl (%%esi,%%ecx,4)\n\t"
        "jmp 1b\n"
        "2:\n\t"
        "call *%%eax\n\t"
        "movl %%edi, %%esp\n\t"
        : "+a"(f), "+S"(args), "+c"(count), "+d"(pad) : : "edi", "ebx", "memory", "cc");
    if (returnsNumber) __asm__ volatile ("fstpl %0" : "=m"(result));
    return result;
}
#endif

static void invoke(FARPROC f, int kind, int *mode, int nIn, int nOut)
{
    enum { length = 255 }; /* Fortran wants the length of a text after it, as EES gives it, or after everything */
    /* The routine sees the numbers of the call as they are; it may not change LibreSolvE's. */
    int n = nIn, m = nOut;
#ifdef _WIN64
    if (kind == 1) outputs[0] = ((double (*)(char *, int *, Rec *))f)(text, mode, nIn ? in : NULL);
    else if (kind == 2) ((void (*)(char *, int *, Rec *, Rec *))f)(text, mode, nIn ? in : NULL, nOut ? out : NULL);
    else ((void (*)(char *, size_t, int *, int *, double *, int *, double *, size_t))f)(text, length, mode, &n, inputs, &m, outputs, length);
#else
    if (kind == 1) { const void *a[] = { text, mode, nIn ? in : NULL }; outputs[0] = call(f, a, 3, 1); }
    else if (kind == 2) { const void *a[] = { text, mode, nIn ? in : NULL, nOut ? out : NULL }; call(f, a, 4, 0); }
    else {
        const void *a[] = { text, (void *)(intptr_t)length, mode, &n, inputs, &m, outputs, (void *)(intptr_t)length };
        call(f, a, 8, 0);
    }
#endif
}

/* The routine with this name, in capitals or not, and with or without the decoration of stdcall: _name@32. */
static FARPROC find(HMODULE dll, const char *name)
{
    FARPROC f = GetProcAddress(dll, name);
    if (f) return f;
    BYTE *base = (BYTE *)dll;
    IMAGE_NT_HEADERS *nt = (IMAGE_NT_HEADERS *)(base + ((IMAGE_DOS_HEADER *)base)->e_lfanew);
    DWORD at = nt->OptionalHeader.DataDirectory[IMAGE_DIRECTORY_ENTRY_EXPORT].VirtualAddress;
    if (!at) return NULL;
    IMAGE_EXPORT_DIRECTORY *table = (IMAGE_EXPORT_DIRECTORY *)(base + at);
    DWORD *names = (DWORD *)(base + table->AddressOfNames);
    int wanted = (int)strlen(name);
    for (DWORD i = 0; i < table->NumberOfNames; i++) {
        const char *full = (const char *)(base + names[i]), *s = full;
        if (*s == '_' && *name != '_') s++;
        if (_strnicmp(s, name, wanted) == 0 && (s[wanted] == 0 || s[wanted] == '@')) return GetProcAddress(dll, full);
    }
    return NULL;
}

static void load(void)
{
    static WCHAR path[32768];
    int32_t n = getInt();
    if (n < 0 || n >= 32767) ExitProcess(2);
    get(path, 2 * n);
    path[n] = 0;
    if (dllCount == 256) { fail("too many DLLs"); return; }
    HMODULE dll = LoadLibraryExW(path, NULL, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!dll) {
        char why[512]; DWORD code = GetLastError();
        int used = wsprintfA(why, "Windows cannot load it (error %lu): ", (unsigned long)code);
        if (!FormatMessageA(FORMAT_MESSAGE_FROM_SYSTEM | FORMAT_MESSAGE_IGNORE_INSERTS, NULL, code, 0x409, why + used, 400, NULL)) lstrcpyA(why + used, "no reason given");
        fail(why);
        return;
    }
    WCHAR *end = wcsrchr(path, L'\\');
    if (end) end[1] = 0;
    folders[dllCount] = _wcsdup(path);
    dlls[dllCount++] = dll;
    putInt(0);
    static const char *lists[] = { "DLFNames", "DLPNames", "FDLNames" };
    for (int i = 0; i < 3; i++) {
        FARPROC volatile f = find(dll, lists[i]);
        memset(text, 0, sizeof text);
        if (f) {
            if (__builtin_setjmp((void **)back) == 0) {
                calling = 1;
#ifdef _WIN64
                ((void (*)(char *, size_t))f)(text, 255);
#else
                { const void *a[] = { text, (void *)255, (void *)255 }; call(f, a, 3, 0); }
#endif
                calling = 0;
            } else memset(text, 0, sizeof text);
        }
        text[TEXT_SIZE - 1] = 0;
        putText(text);
    }
}

static void callOne(void)
{
    static char name[300];
    int32_t dll = getInt(), kind = getInt();
    getText(name, sizeof name);
    memset(text, 0, sizeof text);
    getText(text, 256);
    int mode = getInt();
    int32_t nIn = getInt();
    if (nIn < 0 || nIn > MAX_VALUES) ExitProcess(2);
    get(inputs, 8 * nIn);
    int32_t nOut = getInt();
    if (nOut < 0 || nOut > MAX_VALUES) ExitProcess(2);

    FARPROC volatile f = dll >= 0 && dll < dllCount ? find(dlls[dll], name) : NULL;
    if (!f) { fail("there is no such routine in it"); return; }
    for (int i = 0; i < nIn; i++) { in[i].value = inputs[i]; in[i].next = i + 1 < nIn ? &in[i + 1] : NULL; }
    for (int i = 0; i < nOut; i++) { out[i].value = 0; out[i].next = i + 1 < nOut ? &out[i + 1] : NULL; }
    memset(outputs, 0, sizeof outputs);
    SetCurrentDirectoryW(folders[dll]); /* some look for their data there */
    if (__builtin_setjmp((void **)back) != 0) { _fpreset(); fail(nameOf(error)); return; }
    calling = 1;
    invoke(f, kind, &mode, nIn, nOut);
    calling = 0;
    text[TEXT_SIZE - 1] = 0;
    putInt(0);
    putInt(mode);
    putText(text);
    if (kind == 2) for (int i = 0; i < nOut; i++) outputs[i] = out[i].value;
    put(outputs, 8 * nOut);
}

int main(void)
{
    HANDLE self = GetCurrentProcess();
    /* What a routine prints must not come between the answers. */
    if (!DuplicateHandle(self, GetStdHandle(STD_INPUT_HANDLE), self, &from, 0, FALSE, DUPLICATE_SAME_ACCESS)
        || !DuplicateHandle(self, GetStdHandle(STD_OUTPUT_HANDLE), self, &to, 0, FALSE, DUPLICATE_SAME_ACCESS)) return 4;
    HANDLE nothing = CreateFileA("NUL", GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, NULL, OPEN_EXISTING, 0, NULL);
    int file = _open("NUL", _O_RDWR); /* the C library has handles of its own */
    _dup2(file, 0);
    _dup2(file, 1);
    SetStdHandle(STD_INPUT_HANDLE, nothing);
    SetStdHandle(STD_OUTPUT_HANDLE, nothing);
    SetErrorMode(SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX);
    SetUnhandledExceptionFilter(onError);
    for (;;) {
        switch (getInt()) {
            case 1: load(); break;
            case 2: callOne(); break;
            default: return 2;
        }
        answer();
    }
}
