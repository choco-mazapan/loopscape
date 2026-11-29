/* Test helper for test-mpv.sh: sends mpv JSON IPC commands from a script file, one per line, and prints every
   command, reply and event. A line "sleep N" waits N ms while still printing what mpv sends.
   Usage: ipc.exe <pipe name> <script>
   Build: x86_64-w64-mingw32-gcc -O2 -o ipc.exe ipc.c */
#include <windows.h>
#include <stdio.h>
#include <string.h>

static HANDLE pipe;

static void drain(DWORD ms)
{
    DWORD end = GetTickCount() + ms;
    char buf[8192];
    do {
        DWORD avail = 0, n;
        if (!PeekNamedPipe(pipe, NULL, 0, NULL, &avail, NULL)) return;  /* mpv closed the pipe */
        if (avail) {
            if (ReadFile(pipe, buf, avail < sizeof buf - 1 ? avail : sizeof buf - 1, &n, NULL)) {
                buf[n] = 0;
                fputs(buf, stdout);
                fflush(stdout);
            }
        } else {
            Sleep(20);
        }
    } while (GetTickCount() < end);
}

int main(int argc, char **argv)
{
    char path[256], line[16384];
    FILE *f;
    int i, ms;
    DWORD n;

    if (argc != 3) { fputs("usage: ipc.exe <pipe name> <script>\n", stderr); return 2; }
    snprintf(path, sizeof path, "\\\\.\\pipe\\%s", argv[1]);
    for (i = 0; i < 300; i++) {  /* mpv creates the pipe a moment after it starts */
        pipe = CreateFileA(path, GENERIC_READ | GENERIC_WRITE, 0, NULL, OPEN_EXISTING, 0, NULL);
        if (pipe != INVALID_HANDLE_VALUE) break;
        Sleep(100);
    }
    if (pipe == INVALID_HANDLE_VALUE) { puts("no pipe"); return 1; }
    f = fopen(argv[2], "r");
    if (!f) { puts("no script"); return 1; }
    while (fgets(line, sizeof line, f)) {
        if (sscanf(line, "sleep %d", &ms) == 1) { drain(ms); continue; }
        printf(">> %s", line);
        WriteFile(pipe, line, (DWORD)strlen(line), &n, NULL);
        drain(300);
    }
    drain(500);
    return 0;
}
