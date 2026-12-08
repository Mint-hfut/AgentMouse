#define UNICODE
#define _UNICODE
#define WINVER 0x0A00
#define _WIN32_WINNT 0x0A00
#include <windows.h>
#include <commctrl.h>
#include <stdio.h>

typedef struct {
    DWORD magic,version,pid,thread;
    ULONGLONG window,started,expires;
    DWORD input_tick;
    volatile LONG enabled;
    DWORD scope;
    volatile LONG pointer_sequence;
    LONG pointer_x,pointer_y;
    DWORD pointer_buttons;
    volatile LONG pointer_enabled;
    ULONGLONG nonce;
    volatile LONG modifiers;    /* 1=Shift 2=Ctrl 4=Alt 8=Win, virtual while keys_enabled */
    volatile LONG keys_enabled;
    volatile LONG protect;      /* 1 only while an agent action is in flight */
    DWORD reserved;
} CONTROL;
static __thread HWND target;
static __thread DWORD owner_thread;
static __thread HANDLE mapping;
static __thread CONTROL *control;
static HMODULE retained_module;
static __thread UINT_PTR timer_id;
static __thread BOOL thread_global_counted;
static volatile LONG activation_blocks,focus_blocks,position_blocks;
static volatile LONG global_guard_active;
static volatile LONG global_guard_protect;
static volatile LONGLONG global_guard_expires;
static PVOID volatile global_guard_target;
static __thread HWND virtual_focus;
static __thread HWND virtual_capture;
static __thread LONG last_sync_seq;
static HWND (WINAPI *system_foreground)(void);
static HWND (WINAPI *system_active)(void);
static HWND (WINAPI *system_focus)(void);
static HWND (WINAPI *system_get_window)(HWND,UINT);
static void release_tracked_hover(void);
static BOOL session_alive(void) {
    return GetCurrentThreadId()==owner_thread && target && control && control->enabled && GetTickCount64()<control->expires;
}
static BOOL in_process_scope(void) {
    if(session_alive())return control->scope!=0;
    if(InterlockedCompareExchange(&global_guard_active,0,0)!=0){
        ULONGLONG exp=(ULONGLONG)InterlockedCompareExchange64(&global_guard_expires,0,0);
        return GetTickCount64()<exp;
    }
    return FALSE;
}
/* Keeps background Z-order/activation protection active across ALL threads in the process (e.g. Qt/Chrome IPC or tray worker threads
   calling SwitchToThisWindow/SetForegroundWindow/ShowWindowAsync/SetWindowPlacement), immediately yielding if the user brings this app to foreground. */
static BOOL zorder_guard(void) {
    BOOL alive=FALSE,prot=FALSE;
    HWND tgt=target;
    if(session_alive()){
        alive=TRUE;
        prot=control->protect!=0;
        if(control->scope){
            InterlockedExchange64(&global_guard_expires,(LONGLONG)control->expires);
            InterlockedExchange(&global_guard_protect,control->protect);
        }
    }else if(InterlockedCompareExchange(&global_guard_active,0,0)!=0){
        ULONGLONG exp=(ULONGLONG)InterlockedCompareExchange64(&global_guard_expires,0,0);
        if(GetTickCount64()<exp){
            alive=TRUE;
            prot=InterlockedCompareExchange(&global_guard_protect,0,0)!=0;
            tgt=(HWND)InterlockedCompareExchangePointer(&global_guard_target,NULL,NULL);
        }
    }
    if(!alive)return FALSE;
    HWND fg=system_foreground?system_foreground():GetForegroundWindow();
    if(!fg)return prot;
    DWORD fpid=0;GetWindowThreadProcessId(fg,&fpid);
    if((tgt&&fg==tgt) || (in_process_scope()&&fpid==GetCurrentProcessId()))return FALSE;
    return TRUE;
}
static BOOL active(void) {
    if(!session_alive() || !control->protect)return FALSE;
    HWND foreground=system_foreground?system_foreground():GetForegroundWindow();
    if(foreground){
        DWORD fpid=0,fthread=GetWindowThreadProcessId(foreground,&fpid);
        /* Never spoof GetKeyState/GetKeyboardState/GetForegroundWindow/GetFocus when the user's real OS
           foreground window is our target, shares this UI thread, or belongs to this process. */
        if(foreground==target || fthread==GetCurrentThreadId() || fpid==GetCurrentProcessId())return FALSE;
    }
    return TRUE;
}
#define AM_PROCESS_SCOPE
#define AM_VIRTUAL_POINTER
#include "activation-policy.h"
__declspec(dllexport) BOOL WINAPI ReadSystemPointer(POINT *point){
    return system_physical_cursor?system_physical_cursor(point):GetPhysicalCursorPos(point);
}
static UINT message(LPCWSTR suffix) {
    WCHAR name[100];swprintf(name,100,L"AgentMouse.Guard.v5.%ls",suffix);return RegisterWindowMessageW(name);
}
static LRESULT CALLBACK subclass(HWND,UINT,WPARAM,LPARAM,UINT_PTR,DWORD_PTR);
static void disarm(void) {
    HWND old=target;
    release_tracked_hover();
    if(thread_global_counted){
        thread_global_counted=FALSE;
        if(InterlockedDecrement(&global_guard_active)<=0){
            InterlockedExchange(&global_guard_active,0);
            InterlockedExchange(&global_guard_protect,0);
            InterlockedExchange64(&global_guard_expires,0);
            InterlockedExchangePointer(&global_guard_target,NULL);
        }
    }
    target=NULL;virtual_focus=NULL;virtual_capture=NULL;last_sync_seq=0;
    if(timer_id){KillTimer(old,timer_id);timer_id=0;}
    if(old)RemoveWindowSubclass(old,subclass,0x414d4752);
    if(control){UnmapViewOfFile(control);control=NULL;}
    if(mapping){CloseHandle(mapping);mapping=NULL;}
}
static LRESULT CALLBACK subclass(HWND w,UINT msg,WPARAM wp,LPARAM lp,UINT_PTR id,DWORD_PTR data) {
    (void)id;(void)data;
    BOOL matches=control&&control->nonce==(ULONGLONG)wp;
    if(msg==message(L"Ready"))return matches&&session_alive();
    if(msg==message(L"Stats"))return matches?((InterlockedCompareExchange(&activation_blocks,0,0)&255) | ((InterlockedCompareExchange(&focus_blocks,0,0)&255)<<8) | ((InterlockedCompareExchange(&position_blocks,0,0)&255)<<16)):0;
    if(msg==message(L"PointerStats"))return matches?pointer_reads:0;
    if(msg==message(L"Sync")&&matches){last_sync_seq=(LONG)lp;return 1;}
    if(msg==message(L"SyncSeq"))return matches?last_sync_seq:0;
    if(msg==message(L"SetVirtualFocus")&&matches){virtual_focus=(HWND)lp;return 1;}
    if(msg==message(L"YieldForeground")&&matches){
        HWND restore=(HWND)lp;
        strip_topmost_if_needed(w);
        original_position(w,HWND_BOTTOM,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE|SWP_NOACTIVATE);
        if(restore && IsWindow(restore) && restore!=w)original_foreground(restore);
        return 1;
    }
    if(msg==message(L"WakeOcclusion")&&matches){
        original_position(w,NULL,0,0,0,0,SWP_NOMOVE|SWP_NOSIZE|SWP_NOZORDER|SWP_NOACTIVATE|SWP_FRAMECHANGED);
        NotifyWinEvent(EVENT_OBJECT_LOCATIONCHANGE,w,OBJID_WINDOW,CHILDID_SELF);
        NotifyWinEvent(EVENT_OBJECT_SHOW,w,OBJID_WINDOW,CHILDID_SELF);
        RedrawWindow(w,NULL,NULL,RDW_INVALIDATE|RDW_ALLCHILDREN|RDW_FRAME);
        return 1;
    }
    if(msg==WM_TIMER && wp==timer_id){
        if(!session_alive()){disarm();return DefSubclassProc(w,msg,wp,lp);}
        if(control->scope){
            InterlockedExchange64(&global_guard_expires,(LONGLONG)control->expires);
            InterlockedExchange(&global_guard_protect,control->protect);
        }
        return DefSubclassProc(w,msg,wp,lp);
    }
    if((msg==message(L"End")&&matches) || msg==WM_NCDESTROY){
        disarm();return DefSubclassProc(w,msg,wp,lp);
    }
    if(msg==WM_MOUSEACTIVATE && zorder_guard()){
        InterlockedIncrement(&activation_blocks);
        return MA_NOACTIVATE;
    }
    if(msg==WM_SYSCOMMAND && zorder_guard()){
        UINT cmd=(UINT)(wp&0xFFF0);
        if(cmd==SC_RESTORE || cmd==SC_MAXIMIZE){InterlockedIncrement(&activation_blocks);return 0;}
    }
    if(msg==WM_WINDOWPOSCHANGING && zorder_guard()){
        WINDOWPOS *p=(WINDOWPOS*)lp;
        if(!(p->flags&SWP_NOZORDER))InterlockedIncrement(&position_blocks);
        p->flags|=SWP_NOACTIVATE|SWP_NOZORDER;
    }
    return DefSubclassProc(w,msg,wp,lp);
}
__declspec(dllexport) LRESULT CALLBACK GuardMessages(int code,WPARAM wp,LPARAM lp) {
    if(code>=0){
        CWPSTRUCT *event=(CWPSTRUCT*)lp;
        if(event->message==message(L"Begin")){
            DWORD pid=0,thread=GetWindowThreadProcessId(event->hwnd,&pid);
            if(pid!=GetCurrentProcessId() || thread!=GetCurrentThreadId())return CallNextHookEx(NULL,code,wp,lp);
            /* The latest controller transaction replaces a stale one from an earlier controller instance. */
            disarm();WCHAR name[160];swprintf(name,160,L"Local\\AgentMouse.Guard.v5.%lu.%lu.%016llx",pid,thread,(unsigned long long)event->wParam);
            mapping=OpenFileMappingW(FILE_MAP_READ,FALSE,name);
            if(mapping)control=(CONTROL*)MapViewOfFile(mapping,FILE_MAP_READ,0,0,sizeof(CONTROL));
            FILETIME created,exited,kernel,user;ULARGE_INTEGER started;started.QuadPart=0;
            if(GetProcessTimes(GetCurrentProcess(),&created,&exited,&kernel,&user)){started.LowPart=created.dwLowDateTime;started.HighPart=created.dwHighDateTime;}
            ULONGLONG now=GetTickCount64();
            if(!control || control->magic!=0x414d4731 || control->version!=5 || control->nonce!=(ULONGLONG)event->wParam || control->scope>1 || control->pid!=pid || control->thread!=thread || control->window!=(UINT_PTR)event->hwnd || control->started!=started.QuadPart || control->expires<=now || control->expires-now>7000 || !control->enabled || (!control->scope&&(!IsWindowVisible(event->hwnd)||IsIconic(event->hwnd)))){
                disarm();return CallNextHookEx(NULL,code,wp,lp);
            }
            if(!retained_module)GetModuleHandleExW(GET_MODULE_HANDLE_EX_FLAG_FROM_ADDRESS,(LPCWSTR)GuardMessages,&retained_module);
            if(!retained_module || !install_early() || !SetWindowSubclass(event->hwnd,subclass,0x414d4752,0)){
                SetPropW(event->hwnd,L"AgentMouse.Guard.Error.v5",(HANDLE)(UINT_PTR)pointer_hook_error);
                disarm();return CallNextHookEx(NULL,code,wp,lp);
            }
            target=event->hwnd;owner_thread=thread;
            InterlockedExchange(&activation_blocks,0);InterlockedExchange(&focus_blocks,0);InterlockedExchange(&position_blocks,0);
            if(control->scope){
                InterlockedExchange64(&global_guard_expires,(LONGLONG)control->expires);
                InterlockedExchange(&global_guard_protect,control->protect);
                InterlockedExchangePointer(&global_guard_target,(PVOID)event->hwnd);
                if(!thread_global_counted){thread_global_counted=TRUE;InterlockedIncrement(&global_guard_active);}
            }
            virtual_focus=NULL;virtual_capture=NULL;last_sync_seq=0;
            pointer_cached=pointer_shape_assigned=FALSE;pointer_reads=0;pointer_sequence=0;
            timer_id=SetTimer(target,0,50,NULL);if(!timer_id)disarm();
        }
    }
    return CallNextHookEx(NULL,code,wp,lp);
}
