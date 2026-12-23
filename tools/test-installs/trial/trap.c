/* A DLL that writes down which program loaded it. The trial sets it as COR_PROFILER. */
#include <windows.h>
#include <string.h>
BOOL WINAPI DllMain(HINSTANCE self, DWORD why, LPVOID rest)
{
    if (why == DLL_PROCESS_ATTACH) {
        char text[1100]; DWORD done;
        HANDLE file = CreateFileA("C:\\trap\\profiler.txt", FILE_APPEND_DATA, 7, NULL, OPEN_ALWAYS, 0, NULL);
        DWORD size = GetModuleFileNameA(NULL, text, 1000);
        text[size++] = '\r'; text[size++] = '\n';
        WriteFile(file, text, size, &done, NULL);
        CloseHandle(file);
    }
    return TRUE;
}
