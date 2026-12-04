// TPGC application shell.
//
// This is the program the user starts. It owns the application window, starts
// the calibration engine (the daemon, inside the bundled runtime) and stops it
// again on exit. The interface is drawn by the WebView2 component of Windows
// and reaches the engine over a loopback port.
//
// Layout it expects next to TPGC.exe:
//   runtime\            the bundled POSIX runtime (usr\bin\bash.exe, perl, ...)
//   WebView2Loader.dll
// A development build can point at another runtime with TPGC.ini:
//   runtime=C:\path\to\msys64
#define UNICODE
#define _UNICODE
#define WIN32_LEAN_AND_MEAN
#include <winsock2.h>
#include <ws2tcpip.h>
#include <windows.h>
#include <shellapi.h>
#include <shlobj.h>
#include <shlwapi.h>
#include <string>
#include <atomic>
#include "WebView2.h"

#define APP_TITLE L"TPGC"
#define WM_ENGINE_READY (WM_APP + 1)
#define WM_ENGINE_FAILED (WM_APP + 2)
#define WM_TRAY (WM_APP + 3)
#define ID_TRAY_SHOW 1001
#define ID_TRAY_EXIT 1002

static HWND g_hwnd;
static HANDLE g_job;
static HANDLE g_engine_process;
static std::atomic<int> g_port{0};
static std::atomic<bool> g_quit{false};
static ICoreWebView2Controller *g_controller;
static ICoreWebView2 *g_webview;
static std::wstring g_status = L"Starting the calibration engine\u2026";
static std::wstring g_runtime;
static NOTIFYICONDATAW g_tray;

static std::wstring exe_dir() {
  wchar_t path[MAX_PATH];
  GetModuleFileNameW(nullptr, path, MAX_PATH);
  PathRemoveFileSpecW(path);
  return path;
}

static std::wstring find_runtime() {
  std::wstring dir = exe_dir();
  wchar_t value[MAX_PATH] = L"";
  std::wstring ini = dir + L"\\TPGC.ini";
  GetPrivateProfileStringW(L"TPGC", L"runtime", L"", value, MAX_PATH, ini.c_str());
  std::wstring runtime = value[0] ? value : dir + L"\\runtime";
  if (!PathFileExistsW((runtime + L"\\usr\\bin\\bash.exe").c_str())) return L"";
  return runtime;
}

// One HTTP GET to the loopback engine; true when it answers 200 with "ok".
static bool ping_engine(int port) {
  SOCKET s = socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
  if (s == INVALID_SOCKET) return false;
  DWORD timeout = 1500;
  setsockopt(s, SOL_SOCKET, SO_RCVTIMEO, (const char *)&timeout, sizeof(timeout));
  setsockopt(s, SOL_SOCKET, SO_SNDTIMEO, (const char *)&timeout, sizeof(timeout));
  sockaddr_in addr{};
  addr.sin_family = AF_INET;
  addr.sin_port = htons((u_short)port);
  addr.sin_addr.s_addr = htonl(INADDR_LOOPBACK);
  bool ok = false;
  if (connect(s, (sockaddr *)&addr, sizeof(addr)) == 0) {
    const char request[] = "GET /api/ping HTTP/1.0\r\nHost: 127.0.0.1\r\n\r\n";
    send(s, request, (int)sizeof(request) - 1, 0);
    char reply[512];
    int total = 0, n;
    while (total < (int)sizeof(reply) - 1 && (n = recv(s, reply + total, (int)sizeof(reply) - 1 - total, 0)) > 0) total += n;
    reply[total] = 0;
    ok = strstr(reply, " 200 ") && strstr(reply, "\"ok\":1");
  }
  closesocket(s);
  return ok;
}

static bool start_engine() {
  g_job = CreateJobObjectW(nullptr, nullptr);
  JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits{};
  // Everything the engine starts (renderer, meter tools, workers) ends with us.
  limits.BasicLimitInformation.LimitFlags = JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE;
  SetInformationJobObject(g_job, JobObjectExtendedLimitInformation, &limits, sizeof(limits));

  std::wstring bash = g_runtime + L"\\usr\\bin\\bash.exe";
  // Only the runtime's own tools are on PATH: a missing command must fail
  // rather than fall through to a Windows program of the same name.
  std::wstring command = L"\"" + bash + L"\" -lc \"export PATH=/usr/local/bin:/usr/bin; cd /; exec perl /usr/sbin/PGeneratord.pl --foreground >/tmp/boot.out 2>&1\"";
  SetEnvironmentVariableW(L"MSYSTEM", L"MSYS");
  SetEnvironmentVariableW(L"MSYS2_PATH_TYPE", L"strict");
  SetEnvironmentVariableW(L"TPGC_SHELL_PID", std::to_wstring(GetCurrentProcessId()).c_str());
  STARTUPINFOW si{};
  si.cb = sizeof(si);
  PROCESS_INFORMATION pi{};
  if (!CreateProcessW(nullptr, command.data(), nullptr, nullptr, FALSE, CREATE_NO_WINDOW | CREATE_SUSPENDED, nullptr, g_runtime.c_str(), &si, &pi)) return false;
  AssignProcessToJobObject(g_job, pi.hProcess);
  ResumeThread(pi.hThread);
  CloseHandle(pi.hThread);
  g_engine_process = pi.hProcess;
  return true;
}

static DWORD WINAPI wait_for_engine(void *) {
  static const int ports[] = {80, 8080};
  for (int attempt = 0; attempt < 240 && !g_quit; attempt++) {
    for (int port : ports) {
      if (ping_engine(port)) {
        g_port = port;
        PostMessageW(g_hwnd, WM_ENGINE_READY, 0, 0);
        return 0;
      }
    }
    Sleep(500);
  }
  if (!g_quit) PostMessageW(g_hwnd, WM_ENGINE_FAILED, 0, 0);
  return 0;
}

static void resize_webview() {
  if (!g_controller) return;
  RECT bounds;
  GetClientRect(g_hwnd, &bounds);
  g_controller->put_Bounds(bounds);
}

// Minimal COM callback objects (no WRL with this toolchain).
template <class Interface, class Arg>
struct Handler : Interface {
  typedef HRESULT (*Fn)(HRESULT, Arg *);
  Fn fn;
  LONG refs = 1;
  explicit Handler(Fn f) : fn(f) {}
  HRESULT STDMETHODCALLTYPE QueryInterface(REFIID riid, void **out) override {
    if (riid == IID_IUnknown || riid == __uuidof(Interface)) { *out = this; AddRef(); return S_OK; }
    *out = nullptr;
    return E_NOINTERFACE;
  }
  ULONG STDMETHODCALLTYPE AddRef() override { return InterlockedIncrement(&refs); }
  ULONG STDMETHODCALLTYPE Release() override { LONG r = InterlockedDecrement(&refs); if (!r) delete this; return r; }
  HRESULT STDMETHODCALLTYPE Invoke(HRESULT result, Arg *arg) override { return fn(result, arg); }
};

static HRESULT on_controller(HRESULT result, ICoreWebView2Controller *controller) {
  if (FAILED(result) || !controller) {
    g_status = L"The interface component (WebView2) could not start.";
    InvalidateRect(g_hwnd, nullptr, TRUE);
    return S_OK;
  }
  g_controller = controller;
  g_controller->AddRef();
  g_controller->get_CoreWebView2(&g_webview);
  ICoreWebView2Settings *settings = nullptr;
  if (SUCCEEDED(g_webview->get_Settings(&settings)) && settings) {
    settings->put_IsStatusBarEnabled(FALSE);
    settings->put_AreDefaultContextMenusEnabled(FALSE);
    settings->put_IsZoomControlEnabled(TRUE);
    settings->Release();
  }
  ICoreWebView2Controller2 *controller2 = nullptr;
  if (SUCCEEDED(g_controller->QueryInterface(__uuidof(ICoreWebView2Controller2), (void **)&controller2)) && controller2) {
    COREWEBVIEW2_COLOR dark = {255, 11, 13, 20};
    controller2->put_DefaultBackgroundColor(dark);
    controller2->Release();
  }
  resize_webview();
  std::wstring url = L"http://127.0.0.1:" + std::to_wstring(g_port.load()) + L"/";
  g_webview->Navigate(url.c_str());
  return S_OK;
}

static HRESULT on_environment(HRESULT result, ICoreWebView2Environment *environment) {
  if (FAILED(result) || !environment) {
    g_status = L"Microsoft Edge WebView2 Runtime is missing. Install it from Microsoft and start TPGC again.";
    InvalidateRect(g_hwnd, nullptr, TRUE);
    return S_OK;
  }
  environment->CreateCoreWebView2Controller(g_hwnd, new Handler<ICoreWebView2CreateCoreWebView2ControllerCompletedHandler, ICoreWebView2Controller>(on_controller));
  return S_OK;
}

typedef HRESULT(STDAPICALLTYPE *CreateEnvironmentFn)(PCWSTR, PCWSTR, ICoreWebView2EnvironmentOptions *, ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler *);

static void create_webview() {
  HMODULE loader = LoadLibraryW((exe_dir() + L"\\WebView2Loader.dll").c_str());
  auto create = loader ? (CreateEnvironmentFn)GetProcAddress(loader, "CreateCoreWebView2EnvironmentWithOptions") : nullptr;
  if (!create) {
    g_status = L"WebView2Loader.dll is missing from the TPGC folder.";
    InvalidateRect(g_hwnd, nullptr, TRUE);
    return;
  }
  wchar_t local[MAX_PATH];
  SHGetFolderPathW(nullptr, CSIDL_LOCAL_APPDATA, nullptr, 0, local);
  std::wstring data = std::wstring(local) + L"\\TPGC";
  CreateDirectoryW(data.c_str(), nullptr);
  data += L"\\interface";
  create(nullptr, data.c_str(), nullptr, new Handler<ICoreWebView2CreateCoreWebView2EnvironmentCompletedHandler, ICoreWebView2Environment>(on_environment));
}

static void show_window() {
  ShowWindow(g_hwnd, IsIconic(g_hwnd) ? SW_RESTORE : SW_SHOW);
  SetForegroundWindow(g_hwnd);
}

static LRESULT CALLBACK window_proc(HWND hwnd, UINT message, WPARAM wparam, LPARAM lparam) {
  switch (message) {
  case WM_ENGINE_READY:
    create_webview();
    return 0;
  case WM_ENGINE_FAILED:
    g_status = L"The calibration engine did not start. See runtime\\tmp\\boot.out and pg_stderr.log.";
    InvalidateRect(hwnd, nullptr, TRUE);
    return 0;
  case WM_SIZE:
    resize_webview();
    return 0;
  case WM_ERASEBKGND:
    return 1;
  case WM_PAINT: {
    PAINTSTRUCT ps;
    HDC dc = BeginPaint(hwnd, &ps);
    RECT rect;
    GetClientRect(hwnd, &rect);
    HBRUSH brush = CreateSolidBrush(RGB(11, 13, 20));
    FillRect(dc, &rect, brush);
    DeleteObject(brush);
    if (!g_controller) {
      SetBkMode(dc, TRANSPARENT);
      SetTextColor(dc, RGB(201, 205, 224));
      HFONT font = CreateFontW(-MulDiv(14, GetDeviceCaps(dc, LOGPIXELSY), 72), 0, 0, 0, FW_NORMAL, 0, 0, 0, DEFAULT_CHARSET, 0, 0, CLEARTYPE_QUALITY, 0, L"Segoe UI");
      HGDIOBJ old = SelectObject(dc, font);
      DrawTextW(dc, g_status.c_str(), -1, &rect, DT_CENTER | DT_VCENTER | DT_SINGLELINE | DT_NOPREFIX);
      SelectObject(dc, old);
      DeleteObject(font);
    }
    EndPaint(hwnd, &ps);
    return 0;
  }
  case WM_TRAY:
    if (LOWORD(lparam) == WM_LBUTTONUP || LOWORD(lparam) == WM_LBUTTONDBLCLK) show_window();
    if (LOWORD(lparam) == WM_RBUTTONUP) {
      HMENU menu = CreatePopupMenu();
      AppendMenuW(menu, MF_STRING, ID_TRAY_SHOW, L"Open TPGC");
      AppendMenuW(menu, MF_STRING, ID_TRAY_EXIT, L"Exit");
      POINT point;
      GetCursorPos(&point);
      SetForegroundWindow(hwnd);
      TrackPopupMenu(menu, TPM_RIGHTBUTTON, point.x, point.y, 0, hwnd, nullptr);
      DestroyMenu(menu);
    }
    return 0;
  case WM_COMMAND:
    if (LOWORD(wparam) == ID_TRAY_SHOW) show_window();
    if (LOWORD(wparam) == ID_TRAY_EXIT) DestroyWindow(hwnd);
    return 0;
  case WM_DESTROY:
    g_quit = true;
    Shell_NotifyIconW(NIM_DELETE, &g_tray);
    if (g_controller) { g_controller->Close(); g_controller->Release(); g_controller = nullptr; }
    PostQuitMessage(0);
    return 0;
  }
  return DefWindowProcW(hwnd, message, wparam, lparam);
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int show) {
  HANDLE mutex = CreateMutexW(nullptr, TRUE, L"Local\\TPGC.SingleInstance");
  if (GetLastError() == ERROR_ALREADY_EXISTS) {
    HWND existing = FindWindowW(L"TPGCMainWindow", nullptr);
    if (existing) { ShowWindow(existing, IsIconic(existing) ? SW_RESTORE : SW_SHOW); SetForegroundWindow(existing); }
    return 0;
  }
  SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
  CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
  WSADATA wsa;
  WSAStartup(MAKEWORD(2, 2), &wsa);

  WNDCLASSEXW wc{};
  wc.cbSize = sizeof(wc);
  wc.lpfnWndProc = window_proc;
  wc.hInstance = instance;
  wc.hCursor = LoadCursorW(nullptr, IDC_ARROW);
  wc.hIcon = LoadIconW(instance, MAKEINTRESOURCEW(1));
  if (!wc.hIcon) wc.hIcon = LoadIconW(nullptr, IDI_APPLICATION);
  wc.lpszClassName = L"TPGCMainWindow";
  RegisterClassExW(&wc);
  g_hwnd = CreateWindowExW(0, wc.lpszClassName, APP_TITLE L" \u2013 Test Pattern Generator and Calibrator", WS_OVERLAPPEDWINDOW, CW_USEDEFAULT, CW_USEDEFAULT, 1500, 950, nullptr, nullptr, instance, nullptr);

  g_tray.cbSize = sizeof(g_tray);
  g_tray.hWnd = g_hwnd;
  g_tray.uID = 1;
  g_tray.uFlags = NIF_ICON | NIF_MESSAGE | NIF_TIP;
  g_tray.uCallbackMessage = WM_TRAY;
  g_tray.hIcon = wc.hIcon;
  lstrcpynW(g_tray.szTip, APP_TITLE, ARRAYSIZE(g_tray.szTip));
  Shell_NotifyIconW(NIM_ADD, &g_tray);

  g_runtime = find_runtime();
  if (g_runtime.empty()) g_status = L"The TPGC runtime folder is missing. Reinstall TPGC.";
  else if (!start_engine()) g_status = L"The calibration engine could not be started.";
  else CloseHandle(CreateThread(nullptr, 0, wait_for_engine, nullptr, 0, nullptr));

  ShowWindow(g_hwnd, show);
  UpdateWindow(g_hwnd);
  MSG msg;
  while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
    TranslateMessage(&msg);
    DispatchMessageW(&msg);
  }
  // Closing the job ends the engine and everything it started.
  if (g_job) { TerminateJobObject(g_job, 0); CloseHandle(g_job); }
  if (g_engine_process) CloseHandle(g_engine_process);
  WSACleanup();
  CoUninitialize();
  if (mutex) CloseHandle(mutex);
  return 0;
}
