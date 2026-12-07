/* Optional experiment: reject application activation before entering user32. */
#include "MinHook.h"
#include <shellapi.h>
#include <stddef.h>
static BOOL (WINAPI *original_foreground)(HWND);
static BOOL (WINAPI *original_foreground_app)(HWND);
static BOOL (WINAPI *original_allow_foreground)(DWORD);
static BOOL (WINAPI *original_brokered_foreground)(HWND);
static HWND (WINAPI *original_active)(HWND);
static HWND (WINAPI *original_focus)(HWND);
static BOOL (WINAPI *original_position)(HWND,HWND,int,int,int,int,UINT);
static BOOL (WINAPI *original_internal_pos)(HWND,UINT,LPRECT,LPPOINT);
static BOOL (WINAPI *original_show)(HWND,int);
static BOOL (WINAPI *original_show_async)(HWND,int);
static void (WINAPI *original_switch_window)(HWND,BOOL);
static BOOL (WINAPI *original_set_placement)(HWND,const WINDOWPLACEMENT*);
static HDWP (WINAPI *original_defer_position)(HDWP,HWND,HWND,int,int,int,int,UINT);
static BOOL (WINAPI *original_top)(HWND);
static BOOL early_installed;
static HWND (WINAPI *original_create)(DWORD,LPCWSTR,LPCWSTR,DWORD,int,int,int,int,HWND,HMENU,HINSTANCE,LPVOID);
static BOOL (WINAPI *original_create_process)(LPCWSTR,LPWSTR,LPSECURITY_ATTRIBUTES,LPSECURITY_ATTRIBUTES,BOOL,DWORD,LPVOID,LPCWSTR,LPSTARTUPINFOW,LPPROCESS_INFORMATION);
static BOOL (WINAPI *original_notify)(DWORD,PNOTIFYICONDATAW);
static BOOL WINAPI early_notify(DWORD command,PNOTIFYICONDATAW icon){
    BOOL result=original_notify(command,icon);
    // A TaskbarCreated replay can re-add an existing icon; GetRect corroborates it before use.
    if((!result && command!=NIM_ADD) || !active() || !icon || icon->cbSize<offsetof(NOTIFYICONDATAW,uCallbackMessage)+sizeof(UINT))return result;
    DWORD pid=0;
    GetWindowThreadProcessId(icon->hWnd,&pid);
    if(pid!=GetCurrentProcessId())return result;
    UINT_PTR previous=(UINT_PTR)GetPropW(icon->hWnd,L"AgentMouse.TrayIdentifier.v2");
    UINT_PTR identifier=(UINT_PTR)icon->uID+1;
    if((command==NIM_ADD||command==NIM_MODIFY) && (icon->uFlags&NIF_MESSAGE)){
        if(previous&&previous!=identifier)SetPropW(icon->hWnd,L"AgentMouse.TrayAmbiguous.v2",(HANDLE)1);
        SetPropW(icon->hWnd,L"AgentMouse.TrayCallback.v2",(HANDLE)(UINT_PTR)icon->uCallbackMessage);
        SetPropW(icon->hWnd,L"AgentMouse.TrayIdentifier.v2",(HANDLE)identifier);
        if(command==NIM_ADD || !GetPropW(icon->hWnd,L"AgentMouse.TrayVersion.v2")){
            UINT version=0;
            // shortcut: duplicate ADD exposes declared mode only; require full refresh for mismatching apps.
            if(!result && icon->cbSize>=offsetof(NOTIFYICONDATAW,uVersion)+sizeof(UINT))version=icon->uVersion;
            SetPropW(icon->hWnd,L"AgentMouse.TrayVersion.v2",(HANDLE)((UINT_PTR)version+1));
        }
    }
    if(command==NIM_SETVERSION && previous==identifier && icon->cbSize>=offsetof(NOTIFYICONDATAW,uVersion)+sizeof(UINT)){
        SetPropW(icon->hWnd,L"AgentMouse.TrayVersion.v2",(HANDLE)((UINT_PTR)icon->uVersion+1));
    }
    if(command==NIM_DELETE && previous==identifier){
        RemovePropW(icon->hWnd,L"AgentMouse.TrayCallback.v2");
        RemovePropW(icon->hWnd,L"AgentMouse.TrayIdentifier.v2");
        RemovePropW(icon->hWnd,L"AgentMouse.TrayVersion.v2");
    }
    return result;
}

static BOOL protected_window(HWND w) {
#ifdef AM_PROCESS_SCOPE
    DWORD pid=0;
    if(active()&&control->scope&&w){
        GetWindowThreadProcessId(w,&pid);
        if(pid==GetCurrentProcessId())return TRUE;
        GetWindowThreadProcessId(GetAncestor(w,GA_ROOT),&pid);
        return pid==GetCurrentProcessId();
    }
#endif
    return active() && (w==target || GetAncestor(w,GA_ROOT)==target);
}
static BOOL zorder_protected_window(HWND w) {
#ifdef AM_PROCESS_SCOPE
    if(zorder_guard()&&in_process_scope()&&w){
        DWORD pid=0;
        GetWindowThreadProcessId(w,&pid);
        if(pid==GetCurrentProcessId())return TRUE;
        GetWindowThreadProcessId(GetAncestor(w,GA_ROOT),&pid);
        return pid==GetCurrentProcessId();
    }
#endif
    return zorder_guard() && (w==target || GetAncestor(w,GA_ROOT)==target);
}
#ifdef AM_VIRTUAL_POINTER
#include "virtual-pointer.h"
#endif
static HWND real_foreground(void) {
#ifdef AM_VIRTUAL_POINTER
    return system_foreground?system_foreground():GetForegroundWindow();
#else
    return GetForegroundWindow();
#endif
}
static HWND real_get_window(HWND w,UINT cmd) {
#ifdef AM_VIRTUAL_POINTER
    return system_get_window?system_get_window(w,cmd):GetWindow(w,cmd);
#else
    return GetWindow(w,cmd);
#endif
}
static BOOL is_behind_window(HWND front,HWND candidate) {
    if(!front || !candidate || front==candidate)return FALSE;
    HWND cur=real_get_window(front,GW_HWNDNEXT);
    for(int i=0;cur&&i<256;i++,cur=real_get_window(cur,GW_HWNDNEXT))if(cur==candidate)return TRUE;
    return FALSE;
}
/* Picks a Z-order anchor that keeps owned popups (e.g. Qt dropdowns, menus, tooltips) directly above their
   background owner while strictly behind the user's real foreground window, and never in the TOPMOST band. */
static HWND safe_insert_after(HWND w,HWND owner) {
    HWND fg=real_foreground();
    if(!owner || !IsWindow(owner))owner=real_get_window(w,GW_OWNER);
    if(owner && IsWindow(owner) && owner!=w && owner!=fg && is_behind_window(fg,owner)) {
        HWND prev=real_get_window(owner,GW_HWNDPREV);
        if(prev && prev!=w && !(GetWindowLongPtrW(prev,GWL_EXSTYLE)&WS_EX_TOPMOST))return prev;
    }
    if(fg && fg!=w && !(GetWindowLongPtrW(fg,GWL_EXSTYLE)&WS_EX_TOPMOST))return fg;
    return HWND_BOTTOM;
}
static void strip_topmost_if_needed(HWND w) {
    if(w && (GetWindowLongPtrW(w,GWL_EXSTYLE)&WS_EX_TOPMOST))
        original_position(w,HWND_NOTOPMOST,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE);
}
static BOOL WINAPI early_foreground(HWND w) {
    if(zorder_protected_window(w)){InterlockedIncrement(&activation_blocks);SetLastError(ERROR_ACCESS_DENIED);return FALSE;}
    return original_foreground(w);
}
static BOOL WINAPI early_foreground_app(HWND w) {
    if(zorder_protected_window(w)){InterlockedIncrement(&activation_blocks);SetLastError(ERROR_ACCESS_DENIED);return FALSE;}
    return original_foreground_app(w);
}
static BOOL WINAPI early_allow_foreground(DWORD pid) {
    if(zorder_guard()){InterlockedIncrement(&activation_blocks);SetLastError(ERROR_ACCESS_DENIED);return FALSE;}
    return original_allow_foreground(pid);
}
static BOOL WINAPI early_brokered_foreground(HWND w) {
    if(zorder_protected_window(w)){InterlockedIncrement(&activation_blocks);SetLastError(ERROR_ACCESS_DENIED);return FALSE;}
    return original_brokered_foreground(w);
}
static HWND WINAPI early_active(HWND w) {
    if(zorder_protected_window(w)){InterlockedIncrement(&activation_blocks);SetLastError(ERROR_ACCESS_DENIED);return NULL;}
    return original_active(w);
}
static void WINAPI early_switch_window(HWND w,BOOL alt_tab) {
    if(zorder_protected_window(w)){InterlockedIncrement(&activation_blocks);return;}
    original_switch_window(w,alt_tab);
}
static HWND WINAPI early_focus(HWND w) {
    if(zorder_protected_window(w)){
#ifdef AM_VIRTUAL_POINTER
        HWND prev=virtual_focus?virtual_focus:target;
        if(GetCurrentThreadId()==owner_thread)virtual_focus=w;
        HWND root=GetAncestor(w,GA_ROOT),local=system_active?system_active():GetActiveWindow();
        if(w&&root&&local==root)return original_focus(w);
        InterlockedIncrement(&focus_blocks);
        return prev;
#else
        HWND root=GetAncestor(w,GA_ROOT),local=GetActiveWindow();
        if(w&&root&&local==root)return original_focus(w);
        InterlockedIncrement(&focus_blocks);SetLastError(ERROR_ACCESS_DENIED);return NULL;
#endif
    }
    return original_focus(w);
}
static void place_safely(HWND w,HWND owner,UINT extra_flags) {
    HWND after=owner?safe_insert_after(w,owner):HWND_BOTTOM;
    UINT flags=SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE|extra_flags;
    if(!original_position(w,after,0,0,0,0,flags) && after!=HWND_BOTTOM)
        original_position(w,HWND_BOTTOM,0,0,0,0,flags);
}
static BOOL WINAPI early_position(HWND w,HWND after,int x,int y,int cx,int cy,UINT flags) {
    if(zorder_protected_window(w)){
        flags|=SWP_NOACTIVATE;
        if(GetAncestor(w,GA_ROOT)==w){
            BOOL showing=(flags&SWP_SHOWWINDOW)!=0 && !IsWindowVisible(w);
            BOOL was_topmost=(GetWindowLongPtrW(w,GWL_EXSTYLE)&WS_EX_TOPMOST)!=0;
            if(after==HWND_TOPMOST || was_topmost){
                strip_topmost_if_needed(w);
                InterlockedIncrement(&position_blocks);
            }
            if(showing){
                /* Standalone main windows go to HWND_BOTTOM; owned popups sit directly above their owner and strictly behind foreground. */
                HWND owner=real_get_window(w,GW_OWNER);
                after=owner?safe_insert_after(w,owner):HWND_BOTTOM;
                flags&=~SWP_NOZORDER;
                InterlockedIncrement(&position_blocks);
            }else if(was_topmost || is_behind_window(w,real_foreground())){
                /* Already-visible window that somehow rose above user's foreground (or was topmost): push back behind foreground! */
                HWND owner=real_get_window(w,GW_OWNER);
                after=owner?safe_insert_after(w,owner):HWND_BOTTOM;
                flags&=~SWP_NOZORDER;
                InterlockedIncrement(&position_blocks);
            }else{
                if(!(flags&SWP_NOZORDER))InterlockedIncrement(&position_blocks);
                flags|=SWP_NOZORDER;
            }
        }
    }
    BOOL ok=original_position(w,after,x,y,cx,cy,flags);
    if(!ok && zorder_protected_window(w) && GetAncestor(w,GA_ROOT)==w && !(flags&SWP_NOZORDER) && after!=HWND_BOTTOM)
        ok=original_position(w,HWND_BOTTOM,x,y,cx,cy,flags);
    return ok;
}
static HDWP WINAPI early_defer_position(HDWP hdwp,HWND w,HWND after,int x,int y,int cx,int cy,UINT flags) {
    if(zorder_protected_window(w)){
        flags|=SWP_NOACTIVATE;
        if(GetAncestor(w,GA_ROOT)==w){
            if(after==HWND_TOPMOST || (GetWindowLongPtrW(w,GWL_EXSTYLE)&WS_EX_TOPMOST)){
                strip_topmost_if_needed(w);
                InterlockedIncrement(&position_blocks);
            }
            if((flags&SWP_SHOWWINDOW)!=0 && !IsWindowVisible(w)){
                HWND owner=real_get_window(w,GW_OWNER);
                after=owner?safe_insert_after(w,owner):HWND_BOTTOM;
                flags&=~SWP_NOZORDER;
                InterlockedIncrement(&position_blocks);
            }else{
                if(!(flags&SWP_NOZORDER))InterlockedIncrement(&position_blocks);
                flags|=SWP_NOZORDER;
            }
        }
    }
    return original_defer_position(hdwp,w,after,x,y,cx,cy,flags);
}
static BOOL is_showing_command(int command) {
    return command==SW_SHOWNORMAL || command==SW_SHOW || command==SW_RESTORE || command==SW_SHOWDEFAULT ||
           command==SW_SHOWNOACTIVATE || command==SW_SHOWNA || command==SW_SHOWMAXIMIZED;
}
static BOOL WINAPI early_show(HWND w,int command) {
    if(zorder_protected_window(w) && GetAncestor(w,GA_ROOT)==w && is_showing_command(command)) {
        /* Even SW_SHOWNOACTIVATE/SW_SHOWNA can raise a minimized window or WS_EX_TOPMOST Qt popup above the user's foreground. */
        InterlockedIncrement(&activation_blocks);
        BOOL was_topmost=(GetWindowLongPtrW(w,GWL_EXSTYLE)&WS_EX_TOPMOST)!=0;
        strip_topmost_if_needed(w);
#ifdef AM_PROCESS_SCOPE
        if(in_process_scope()){
            BOOL was_iconic=IsIconic(w);
            BOOL was_hidden=!IsWindowVisible(w);
            if(was_iconic){
                /* Move iconic window to bottom BEFORE restoring so DWM never flashes it at Z-order 0 for 1 frame! */
                original_position(w,HWND_BOTTOM,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE);
                original_show(w,SW_SHOWNOACTIVATE);
            }
            if(was_iconic||was_hidden||was_topmost||is_behind_window(w,real_foreground())){
                place_safely(w,real_get_window(w,GW_OWNER),(was_iconic||was_hidden)?SWP_SHOWWINDOW:0);
            }
        }
#endif
        return IsWindowVisible(w);
    }
    return original_show(w,command);
}
static BOOL WINAPI early_show_async(HWND w,int command) {
    if(zorder_protected_window(w) && GetAncestor(w,GA_ROOT)==w && is_showing_command(command)) {
        InterlockedIncrement(&activation_blocks);
        strip_topmost_if_needed(w);
#ifdef AM_PROCESS_SCOPE
        if(in_process_scope()){
            BOOL was_iconic=IsIconic(w);
            BOOL was_hidden=!IsWindowVisible(w);
            if(was_iconic)original_show_async(w,SW_SHOWNOACTIVATE);
            if(was_iconic||was_hidden||is_behind_window(w,real_foreground()))
                place_safely(w,real_get_window(w,GW_OWNER),(was_iconic||was_hidden)?SWP_SHOWWINDOW:0);
        }
#endif
        return TRUE;
    }
    return original_show_async(w,command);
}
static BOOL WINAPI early_set_placement(HWND w,const WINDOWPLACEMENT *wp) {
    if(wp && zorder_protected_window(w) && GetAncestor(w,GA_ROOT)==w && is_showing_command((int)wp->showCmd)) {
        InterlockedIncrement(&activation_blocks);
        WINDOWPLACEMENT copy=*wp;
        copy.showCmd=SW_SHOWNOACTIVATE;
        strip_topmost_if_needed(w);
        BOOL ok=original_set_placement(w,&copy);
        if(ok)place_safely(w,real_get_window(w,GW_OWNER),0);
        return ok;
    }
    return original_set_placement(w,wp);
}
static BOOL WINAPI early_internal_pos(HWND w,UINT cmd,LPRECT rect,LPPOINT pt) {
    if(zorder_protected_window(w) && GetAncestor(w,GA_ROOT)==w && is_showing_command((int)cmd)){
        InterlockedIncrement(&activation_blocks);
        strip_topmost_if_needed(w);
        BOOL ok=original_internal_pos(w,SW_SHOWNOACTIVATE,rect,pt);
        if(ok)place_safely(w,real_get_window(w,GW_OWNER),0);
        return ok;
    }
    return original_internal_pos(w,cmd,rect,pt);
}
static BOOL WINAPI early_top(HWND w) {
    if(zorder_protected_window(w)){
        if(GetAncestor(w,GA_ROOT)!=w)return original_position(w,HWND_TOP,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE);
        InterlockedIncrement(&position_blocks);SetLastError(ERROR_ACCESS_DENIED);return FALSE;
    }
    return original_top(w);
}
static HWND WINAPI early_create(DWORD ex,LPCWSTR cls,LPCWSTR title,DWORD style,int x,int y,int width,int height,HWND parent,HMENU menu,HINSTANCE instance,LPVOID parameter){
    BOOL in_scope=FALSE,suppress=FALSE;
#ifdef AM_PROCESS_SCOPE
    in_scope=zorder_guard()&&in_process_scope()&&!(style&WS_CHILD);
    suppress=in_scope&&(style&WS_VISIBLE);
    /* Never allow a background app's popup/tooltip/dropdown to enter the TOPMOST band above the user's foreground window. */
    if(in_scope && (ex&WS_EX_TOPMOST)){ex&=~WS_EX_TOPMOST;InterlockedIncrement(&position_blocks);}
#endif
    HWND window=original_create(ex,cls,title,suppress?style&~WS_VISIBLE:style,x,y,width,height,parent,menu,instance,parameter);
    if(window&&suppress)place_safely(window,parent,SWP_SHOWWINDOW);
    return window;
}
/* Ensure child processes spawned by a protected background app (e.g. Weixin -> WeChatAppEx) start with SW_SHOWNOACTIVATE. */
static BOOL WINAPI early_create_process(LPCWSTR app,LPWSTR cmd,LPSECURITY_ATTRIBUTES pa,LPSECURITY_ATTRIBUTES ta,BOOL inherit,DWORD flags,LPVOID env,LPCWSTR dir,LPSTARTUPINFOW si,LPPROCESS_INFORMATION pi){
    if(zorder_guard() && si && si->cb==sizeof(STARTUPINFOW)){
        STARTUPINFOW copy=*si;
        copy.dwFlags|=STARTF_USESHOWWINDOW;
        copy.wShowWindow=SW_SHOWNOACTIVATE;
        return original_create_process(app,cmd,pa,ta,inherit,flags,env,dir,&copy,pi);
    }
    return original_create_process(app,cmd,pa,ta,inherit,flags,env,dir,si,pi);
}
static BOOL install_early(void) {
    if(early_installed)return TRUE;
    if(MH_Initialize()!=MH_OK)return FALSE;
    HMODULE w32u=GetModuleHandleW(L"win32u");
#define INSTALL(name,replacement,original) if(MH_CreateHookApi(L"user32",name,(LPVOID)replacement,(LPVOID*)&original)!=MH_OK)goto failed
/* Hook at the win32u.dll NtUser* syscall boundary on Win10/11 so BOTH direct user32 calls AND internal
   user32/DefWindowProcW/CoreMessaging/Qt calls are intercepted before entering the kernel. */
#define INSTALL_NT(u32name,ntname,replacement,original) do { \
    if(w32u && GetProcAddress(w32u,ntname)) { \
        if(MH_CreateHookApi(L"win32u",ntname,(LPVOID)replacement,(LPVOID*)&original)!=MH_OK)goto failed; \
    } else { \
        if(MH_CreateHookApi(L"user32",u32name,(LPVOID)replacement,(LPVOID*)&original)!=MH_OK)goto failed; \
    } \
} while(0)
    INSTALL_NT("SetForegroundWindow","NtUserSetForegroundWindow",early_foreground,original_foreground);
    if(w32u && GetProcAddress(w32u,"NtUserSetForegroundWindowForApplication")){
        if(MH_CreateHookApi(L"win32u","NtUserSetForegroundWindowForApplication",(LPVOID)early_foreground_app,(LPVOID*)&original_foreground_app)!=MH_OK)goto failed;
    }
    if(w32u && GetProcAddress(w32u,"NtUserSetBrokeredForeground")){
        if(MH_CreateHookApi(L"win32u","NtUserSetBrokeredForeground",(LPVOID)early_brokered_foreground,(LPVOID*)&original_brokered_foreground)!=MH_OK)goto failed;
    }
    if(w32u && GetProcAddress(w32u,"NtUserSetInternalWindowPos")){
        if(MH_CreateHookApi(L"win32u","NtUserSetInternalWindowPos",(LPVOID)early_internal_pos,(LPVOID*)&original_internal_pos)!=MH_OK)goto failed;
    }
    INSTALL_NT("AllowSetForegroundWindow","NtUserAllowSetForegroundWindow",early_allow_foreground,original_allow_foreground);
    INSTALL_NT("SetActiveWindow","NtUserSetActiveWindow",early_active,original_active);
    INSTALL_NT("SwitchToThisWindow","NtUserSwitchToThisWindow",early_switch_window,original_switch_window);
    INSTALL_NT("SetFocus","NtUserSetFocus",early_focus,original_focus);
    INSTALL_NT("SetWindowPos","NtUserSetWindowPos",early_position,original_position);
    INSTALL("DeferWindowPos",early_defer_position,original_defer_position);
    INSTALL_NT("ShowWindow","NtUserShowWindow",early_show,original_show);
    INSTALL_NT("ShowWindowAsync","NtUserShowWindowAsync",early_show_async,original_show_async);
    INSTALL_NT("SetWindowPlacement","NtUserSetWindowPlacement",early_set_placement,original_set_placement);
    INSTALL("BringWindowToTop",early_top,original_top);
    INSTALL("CreateWindowExW",early_create,original_create);
#undef INSTALL_NT
#undef INSTALL
    if(GetModuleHandleW(L"kernel32")&&MH_CreateHookApi(L"kernel32","CreateProcessW",(LPVOID)early_create_process,(LPVOID*)&original_create_process)!=MH_OK)goto failed;
    if(GetModuleHandleW(L"shell32")&&MH_CreateHookApi(L"shell32","Shell_NotifyIconW",(LPVOID)early_notify,(LPVOID*)&original_notify)!=MH_OK)goto failed;
#ifdef AM_VIRTUAL_POINTER
    if(!install_pointer_hooks())goto failed;
#endif
    if(MH_EnableHook(MH_ALL_HOOKS)!=MH_OK)goto failed;
    early_installed=TRUE;return TRUE;
failed:
    MH_Uninitialize();return FALSE;
}
