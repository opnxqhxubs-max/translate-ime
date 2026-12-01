// translate-ime: drive the running TranslateIMEServer over its pipe, like the TSF
// DLL does, and print the replies. Used to self-test M3 without a keyboard.
//
// usage: ime-selftest.exe step...
//   type:nihao        letters, each as key-down + key-up
//   key:NAME          one key with modifiers, e.g. key:space key:Return
//                     key:Shift+Return key:Control+l key:Control_L
//                     key:Control+Shift+asciicircum  (the translate_mode key)
//   select:N          mouse click on candidate N (+ the VK_SELECT key)
//   hover:N           mouse hover on candidate N
//   wait:MS           sleep
//   quiet / verbose   print only commit/aux/preedit (default) or everything

#include <windows.h>

#include <WeaselIPC.h>

#include <cstdio>
#include <map>
#include <string>
#include <vector>

namespace {

std::wstring g_reply;
bool g_verbose = false;

bool ReadReply(LPWSTR buffer, DWORD length) {
  g_reply.assign(buffer, wcsnlen(buffer, length));
  return true;
}

void Print(const std::wstring& s) {
  DWORD written = 0;
  if (!WriteConsoleW(GetStdHandle(STD_OUTPUT_HANDLE), s.c_str(),
                     (DWORD)s.size(), &written, NULL)) {  // redirected: UTF-8
    std::string u8(WideCharToMultiByte(CP_UTF8, 0, s.c_str(), (int)s.size(),
                                       NULL, 0, NULL, NULL),
                   '\0');
    WideCharToMultiByte(CP_UTF8, 0, s.c_str(), (int)s.size(), &u8[0],
                        (int)u8.size(), NULL, NULL);
    fwrite(u8.data(), 1, u8.size(), stdout);
    fflush(stdout);
  }
}

// ctx.cand is a boost text archive; pull out the strings for display
std::wstring Candidates(const std::wstring& archive) {
  std::wstring out;
  size_t pos = 0;
  int field = 0;
  // strings appear as "<len> <text>"; just show the readable non-numeric runs
  std::wstring token;
  for (wchar_t c : archive) {
    if (c == L' ') {
      if (!token.empty() && !iswdigit(token[0]))
        out += L"[" + token + L"] ";
      token.clear();
    } else {
      token += c;
    }
  }
  if (!token.empty() && !iswdigit(token[0]))
    out += L"[" + token + L"] ";
  (void)pos;
  (void)field;
  return out;
}

void Show(const wchar_t* what, bool eaten) {
  std::wstring out = std::wstring(what) + L"  eaten=" + (eaten ? L"1" : L"0");
  size_t start = 0;
  while (start < g_reply.size()) {
    size_t end = g_reply.find(L'\n', start);
    if (end == std::wstring::npos)
      end = g_reply.size();
    std::wstring line = g_reply.substr(start, end - start);
    start = end + 1;
    const bool interesting = line.rfind(L"commit=", 0) == 0 ||
                             line.rfind(L"ctx.aux=", 0) == 0 ||
                             line.rfind(L"ctx.preedit=", 0) == 0 ||
                             line.rfind(L"status.composing=", 0) == 0 ||
                             line.rfind(L"status.ascii_mode=", 0) == 0 ||
                             line.rfind(L"config.translate_pending=", 0) == 0;
    if (line.rfind(L"ctx.cand=", 0) == 0)
      out += L"\n    ctx.cand: " + Candidates(line.substr(9));
    else if (interesting || (g_verbose && line.rfind(L"style=", 0) != 0))
      out += L"\n    " + line;
  }
  Print(out + L"\n");
}

const std::map<std::wstring, int> kKeys = {
    {L"space", 0x20},       {L"Return", 0xff0d},    {L"Escape", 0xff1b},
    {L"BackSpace", 0xff08}, {L"Tab", 0xff09},       {L"Select", 0xff60},
    {L"Control_L", 0xffe3}, {L"Shift_L", 0xffe1},   {L"Left", 0xff51},
    {L"Delete", 0xffff},    {L"asciicircum", 0x5e}, {L"comma", 0x2c},
    {L"KP_1", 0xffb1},
};

bool Send(weasel::Client& client, int keycode, int mask, const wchar_t* tag) {
  weasel::KeyEvent ke(keycode, mask);
  bool eaten = client.ProcessKeyEvent(ke);
  g_reply.clear();
  client.GetResponseData(ReadReply);
  wchar_t what[96];
  swprintf_s(what, L"%s 0x%x mask=0x%x", tag, keycode, mask);
  Show(what, eaten);
  return eaten;
}

// press modifiers, the key, release in reverse order (masks like the DLL's)
void Chord(weasel::Client& client, const std::wstring& spec) {
  std::vector<std::wstring> parts;
  size_t start = 0, pos;
  while ((pos = spec.find(L'+', start)) != std::wstring::npos) {
    parts.push_back(spec.substr(start, pos - start));
    start = pos + 1;
  }
  parts.push_back(spec.substr(start));
  int mask = 0;
  std::vector<std::pair<int, int>> mods;  // keycode, mask bit
  for (size_t i = 0; i + 1 < parts.size(); ++i) {
    if (parts[i] == L"Control")
      mods.push_back({0xffe3, 1 << 2});
    else if (parts[i] == L"Shift")
      mods.push_back({0xffe1, 1 << 0});
  }
  for (auto& m : mods) {
    mask |= m.second;
    Send(client, m.first, mask, L"down");
  }
  const std::wstring& name = parts.back();
  int keycode = name.size() == 1 ? name[0] : 0;
  auto it = kKeys.find(name);
  if (it != kKeys.end())
    keycode = it->second;
  if (!keycode) {
    Print(L"unknown key " + name + L"\n");
    return;
  }
  Send(client, keycode, mask, L"down");
  Send(client, keycode, mask | (1 << 14), L"up  ");
  for (auto m = mods.rbegin(); m != mods.rend(); ++m) {
    mask &= ~m->second;
    Send(client, m->first, mask | (1 << 14), L"up  ");
  }
}

}  // namespace

int wmain(int argc, wchar_t* argv[]) {
  weasel::Client client;
  if (!client.Connect()) {
    Print(L"cannot connect to TranslateIMEServer\n");
    return 2;
  }
  client.StartSession();
  if (!client.Echo()) {
    Print(L"cannot start a session\n");
    return 3;
  }
  client.FocusIn();
  for (int i = 1; i < argc; ++i) {
    std::wstring step = argv[i];
    if (step == L"quiet" || step == L"verbose") {
      g_verbose = step == L"verbose";
    } else if (step.rfind(L"type:", 0) == 0) {
      for (wchar_t c : step.substr(5)) {
        Send(client, c, 0, L"down");
        Send(client, c, 1 << 14, L"up  ");
      }
    } else if (step.rfind(L"key:", 0) == 0) {
      Chord(client, step.substr(4));
    } else if (step.rfind(L"select:", 0) == 0) {
      client.SelectCandidateOnCurrentPage(_wtoi(step.c_str() + 7));
      Send(client, 0xff60, 0, L"down");
      Send(client, 0xff60, 1 << 14, L"up  ");
    } else if (step.rfind(L"hover:", 0) == 0) {
      client.HighlightCandidateOnCurrentPage(_wtoi(step.c_str() + 6));
      g_reply.clear();
      client.GetResponseData(ReadReply);
      Show(L"hover", true);
    } else if (step == L"refresh") {  // what the M4 DLL timer does
      bool ok = client.Refresh();
      g_reply.clear();
      if (ok)
        client.GetResponseData(ReadReply);
      Show(L"refresh", ok);
    } else if (step.rfind(L"poll:", 0) == 0) {  // refresh every 120 ms
      const int limit = _wtoi(step.c_str() + 5);
      for (int t = 0; t < limit; t += 120) {
        Sleep(120);
        bool ok = client.Refresh();
        g_reply.clear();
        if (ok)
          client.GetResponseData(ReadReply);
        if (g_reply.find(L"config.translate_pending=1") == std::wstring::npos) {
          Show((L"poll stopped after " + std::to_wstring(t + 120) + L" ms")
                   .c_str(),
               ok);
          break;
        }
      }
    } else if (step.rfind(L"password:", 0) == 0) {
      client.SetPasswordField(_wtoi(step.c_str() + 9) != 0);
      Print(L"-- password field " + step.substr(9) + L"\n");
    } else if (step.rfind(L"wait:", 0) == 0) {
      Print(L"-- wait " + step.substr(5) + L" ms\n");
      Sleep(_wtoi(step.c_str() + 5));
    } else {
      Print(L"unknown step " + step + L"\n");
    }
  }
  client.EndSession();
  return 0;
}
