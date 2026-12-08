/* Pointer queries are virtual only on the protected UI thread during a gesture. */
static BOOL (WINAPI *system_cursor)(LPPOINT);
static BOOL (WINAPI *system_physical_cursor)(LPPOINT);
static DWORD (WINAPI *system_message_position)(void);
static SHORT (WINAPI *system_key_state)(int);
static SHORT (WINAPI *system_async_key_state)(int);
static BOOL (WINAPI *system_keyboard_state)(PBYTE);
static HWND (WINAPI *system_window_point)(POINT);
static HWND (WINAPI *system_window_physical_point)(POINT);
static BOOL (WINAPI *system_enum_windows)(WNDENUMPROC,LPARAM);
static HWND (WINAPI *system_set_capture)(HWND);
static HWND (WINAPI *system_get_capture)(void);
static BOOL (WINAPI *system_release_capture)(void);
static BOOL window_point_api_shared;
static BOOL (WINAPI *system_set_cursor)(int,int);
static BOOL (WINAPI *system_set_physical_cursor)(int,int);
static BOOL (WINAPI *system_clip_cursor)(const RECT*);
static HCURSOR (WINAPI *system_cursor_shape)(void);
static HCURSOR (WINAPI *system_set_cursor_shape)(HCURSOR);
static BOOL (WINAPI *system_cursor_info)(PCURSORINFO);
static UINT (WINAPI *system_send_input)(UINT,LPINPUT,int);
static void (WINAPI *system_keyboard_event)(BYTE,BYTE,DWORD,ULONG_PTR);
static void (WINAPI *system_mouse_event)(DWORD,DWORD,DWORD,DWORD,ULONG_PTR);
static HHOOK (WINAPI *system_set_windows_hook_w)(int,HOOKPROC,HINSTANCE,DWORD);
static HHOOK (WINAPI *system_set_windows_hook_a)(int,HOOKPROC,HINSTANCE,DWORD);
static BOOL (WINAPI *system_track_mouse)(LPTRACKMOUSEEVENT);
static BOOL (WINAPI *system_translate_message)(const MSG*);
#define TRACKED_HOVER_LIMIT 8
static __thread HWND tracked_hover[TRACKED_HOVER_LIMIT];
static __thread DWORD tracked_hover_flags[TRACKED_HOVER_LIMIT];
static __thread LONG pointer_sequence;
static __thread DWORD pointer_buttons;
static __thread POINT pointer_position;
static __thread BOOL pointer_cached;
static __thread UINT pointer_reads;
static __thread HCURSOR pointer_shape;
static __thread BOOL pointer_shape_assigned;
static UINT pointer_hook_error;
static BOOL cursor_api_shared,set_cursor_api_shared;

static BOOL pointer_state(POINT *point,DWORD *buttons){
    if(!active()||!control->pointer_enabled)return FALSE;
    LONG sequence=control->pointer_sequence;
    if(!(sequence&1) && sequence!=pointer_sequence){
        POINT next={control->pointer_x,control->pointer_y};
        DWORD held=control->pointer_buttons;
        MemoryBarrier();
        if(sequence==control->pointer_sequence){
            pointer_position=next;pointer_buttons=held;pointer_sequence=sequence;
            pointer_cached=TRUE;
        }
    }
    if(!pointer_cached)return FALSE;
    *point=pointer_position;*buttons=pointer_buttons;pointer_reads++;return TRUE;
}
static BOOL WINAPI virtual_physical_cursor(LPPOINT point){
    POINT position;DWORD buttons;
    if(point&&pointer_state(&position,&buttons)){*point=position;return TRUE;}
    return system_physical_cursor(point);
}
static BOOL WINAPI virtual_cursor(LPPOINT point){
    POINT position;DWORD buttons;
    if(point&&pointer_state(&position,&buttons)){
        if(!cursor_api_shared)PhysicalToLogicalPointForPerMonitorDPI(target,&position);*point=position;return TRUE;
    }
    return system_cursor(point);
}
static DWORD WINAPI virtual_message_position(void){
    POINT position;DWORD buttons;
    if(pointer_state(&position,&buttons)){
        PhysicalToLogicalPointForPerMonitorDPI(target,&position);
        return MAKELONG(position.x,position.y);
    }
    return system_message_position();
}
static BOOL keys_override(void){
    POINT position;DWORD buttons;
    return active()&&control&&(control->keys_enabled||pointer_state(&position,&buttons));
}
static SHORT modifier_state(int key){
    LONG mask=control->modifiers;
    switch(key){
    case VK_SHIFT:case VK_LSHIFT:return (mask&1)?(SHORT)0x8000:0;
    case VK_CONTROL:case VK_LCONTROL:return (mask&2)?(SHORT)0x8000:0;
    case VK_MENU:case VK_LMENU:return (mask&4)?(SHORT)0x8000:0;
    case VK_LWIN:return (mask&8)?(SHORT)0x8000:0;
    default:return 0;
    }
}
static SHORT virtual_button_state(int key,BOOL asynchronous){
    POINT position;DWORD buttons;
    if((key==VK_SHIFT||key==VK_CONTROL||key==VK_MENU||key==VK_LSHIFT||key==VK_RSHIFT||key==VK_LCONTROL||key==VK_RCONTROL||key==VK_LMENU||key==VK_RMENU||key==VK_LWIN||key==VK_RWIN)&&keys_override())return modifier_state(key);
    if((key==VK_LBUTTON||key==VK_RBUTTON||key==VK_MBUTTON||key==VK_XBUTTON1||key==VK_XBUTTON2)&&pointer_state(&position,&buttons)){
        DWORD mask=key==VK_LBUTTON?1:key==VK_RBUTTON?2:key==VK_MBUTTON?4:key==VK_XBUTTON1?8:16;
        return (buttons&mask)?(SHORT)0x8000:0;
    }
    return asynchronous?system_async_key_state(key):system_key_state(key);
}
static SHORT WINAPI virtual_key_state(int key){return virtual_button_state(key,FALSE);}
static SHORT WINAPI virtual_async_key_state(int key){return virtual_button_state(key,TRUE);}
static BOOL WINAPI virtual_keyboard_state(PBYTE keys){
    BOOL result=system_keyboard_state(keys);POINT position;DWORD buttons;
    if(result&&keys&&pointer_state(&position,&buttons)){
        keys[VK_LBUTTON]=(buttons&1)?0x80:0;keys[VK_RBUTTON]=(buttons&2)?0x80:0;keys[VK_MBUTTON]=(buttons&4)?0x80:0;
        keys[VK_XBUTTON1]=(buttons&8)?0x80:0;keys[VK_XBUTTON2]=(buttons&16)?0x80:0;
    }
    if(result&&keys&&keys_override()){
        const int modifiers[]={VK_SHIFT,VK_CONTROL,VK_MENU,VK_LSHIFT,VK_RSHIFT,VK_LCONTROL,VK_RCONTROL,VK_LMENU,VK_RMENU,VK_LWIN,VK_RWIN};
        for(UINT i=0;i<sizeof(modifiers)/sizeof(modifiers[0]);i++)keys[modifiers[i]]=modifier_state(modifiers[i])?0x80:0;
    }
    return result;
}
/* A real cursor elsewhere would post WM_MOUSELEAVE at once and erase virtual hover; defer it until protection ends. */
static BOOL WINAPI virtual_track_mouse(LPTRACKMOUSEEVENT event){
    POINT position;DWORD buttons;
    if(event&&event->cbSize>=sizeof(TRACKMOUSEEVENT)&&!(event->dwFlags&(TME_CANCEL|TME_QUERY))&&(event->dwFlags&TME_LEAVE)&&pointer_state(&position,&buttons)){
        UINT slot=TRACKED_HOVER_LIMIT;
        for(UINT i=0;i<TRACKED_HOVER_LIMIT;i++){if(tracked_hover[i]==event->hwndTrack){slot=i;break;}if(!tracked_hover[i]&&slot==TRACKED_HOVER_LIMIT)slot=i;}
        if(slot<TRACKED_HOVER_LIMIT){tracked_hover[slot]=event->hwndTrack;tracked_hover_flags[slot]=event->dwFlags;return TRUE;}
    }
    return system_track_mouse(event);
}
static BOOL WINAPI virtual_translate_message(const MSG *msg){
    if(msg&&(msg->message==WM_KEYDOWN||msg->message==WM_SYSKEYDOWN)&&keys_override()&&(control->modifiers&(2|4|8)))return FALSE;
    return system_translate_message(msg);
}
/* While an agent action is in flight, let the target thread see itself as active/focused without touching OS foreground. */
static HWND WINAPI virtual_get_foreground(void){
    if(active()&&target)return target;
    return system_foreground();
}
static HWND WINAPI virtual_get_active(void){
    if(active()&&target)return target;
    return system_active();
}
static HWND WINAPI virtual_get_focus(void){
    if(active()&&target)return virtual_focus?virtual_focus:target;
    return system_focus();
}
static void release_tracked_hover(void){
    for(UINT i=0;i<TRACKED_HOVER_LIMIT;i++){
        if(tracked_hover[i]&&IsWindow(tracked_hover[i]))PostMessageW(tracked_hover[i],(tracked_hover_flags[i]&TME_NONCLIENT)?WM_NCMOUSELEAVE:WM_MOUSELEAVE,0,0);
        tracked_hover[i]=NULL;tracked_hover_flags[i]=0;
    }
}
typedef struct {POINT point;HWND found;} HIT_CONTEXT;
static BOOL CALLBACK pointer_window(HWND window,LPARAM parameter){
    HIT_CONTEXT *hit=(HIT_CONTEXT*)parameter;
    DWORD pid=0;
    if(GetWindowThreadProcessId(window,&pid)!=GetCurrentThreadId()||pid!=GetCurrentProcessId()||!IsWindowVisible(window)||IsIconic(window))return TRUE;
    RECT bounds;GetWindowRect(window,&bounds);
    if(PtInRect(&bounds,hit->point)){hit->found=window;return FALSE;}
    return TRUE;
}
static HWND virtual_hit_window(POINT point,BOOL physical){
    POINT position;DWORD buttons;
    if(pointer_state(&position,&buttons)){
        POINT logical=point;
        if(physical)PhysicalToLogicalPointForPerMonitorDPI(target,&logical);
        HIT_CONTEXT hit={logical,NULL};
        if(system_enum_windows)system_enum_windows(pointer_window,(LPARAM)&hit);
        else EnumWindows(pointer_window,(LPARAM)&hit);
        if(!hit.found&&physical){hit.point=point;if(system_enum_windows)system_enum_windows(pointer_window,(LPARAM)&hit);}
        if(hit.found){
            HWND window=hit.found;
            for(int depth=0;depth<16;depth++){
                POINT local=hit.point;ScreenToClient(window,&local);
                HWND child=ChildWindowFromPointEx(window,local,CWP_SKIPINVISIBLE|CWP_SKIPDISABLED|CWP_SKIPTRANSPARENT);
                if(!child||child==window)break;
                WCHAR cls[64];
                if(GetClassNameW(child,cls,64)&&(wcscmp(cls,L"Chrome_RenderWidgetHostHWND")==0||wcscmp(cls,L"Intermediate D3D Window")==0))break;
                window=child;
            }
            return window;
        }
    }
    return physical&&system_window_physical_point?system_window_physical_point(point):system_window_point(point);
}
static HWND WINAPI virtual_window_point(POINT point){return virtual_hit_window(point,window_point_api_shared);}
static HWND WINAPI virtual_window_physical_point(POINT point){return virtual_hit_window(point,TRUE);}

typedef struct {WNDENUMPROC proc;LPARAM lparam;} ENUM_FILTER;
static BOOL CALLBACK filter_own_process_windows(HWND window,LPARAM parameter){
    ENUM_FILTER *f=(ENUM_FILTER*)parameter;
    DWORD pid=0;GetWindowThreadProcessId(window,&pid);
    if(pid!=GetCurrentProcessId())return TRUE;
    return f->proc(window,f->lparam);
}
/* Hide foreign covering windows across ALL threads (including Chromium/WeChatAppEx's background
   NativeWindowOcclusionTrackerWin worker thread!) while the background session is active so occluded
   browser/Electron pages stay WindowOcclusionState::VISIBLE and render normally instead of blank white. */
static BOOL WINAPI virtual_enum_windows(WNDENUMPROC proc,LPARAM lparam){
    if(zorder_guard()&&proc){
        ENUM_FILTER f={proc,lparam};
        return system_enum_windows(filter_own_process_windows,(LPARAM)&f);
    }
    return system_enum_windows(proc,lparam);
}
static HWND WINAPI virtual_get_window(HWND w,UINT cmd){
    if(zorder_guard()&&cmd==GW_HWNDPREV&&zorder_protected_window(w)){
        HWND cur=system_get_window(w,GW_HWNDPREV);
        while(cur){
            DWORD pid=0;GetWindowThreadProcessId(cur,&pid);
            if(pid==GetCurrentProcessId())return cur;
            cur=system_get_window(cur,GW_HWNDPREV);
        }
        return NULL;
    }
    return system_get_window(w,cmd);
}
/* Emulate mouse capture on the protected background thread so drag/slider gestures work without OS foreground. */
static HWND WINAPI virtual_set_capture(HWND w){
    if(active()&&protected_window(w)){
        HWND prev=virtual_capture;
        virtual_capture=w;
        return prev;
    }
    return system_set_capture(w);
}
static HWND WINAPI virtual_get_capture(void){
    if(active()&&virtual_capture&&IsWindow(virtual_capture))return virtual_capture;
    return system_get_capture();
}
static BOOL WINAPI virtual_release_capture(void){
    if(active()&&virtual_capture){virtual_capture=NULL;return TRUE;}
    return system_release_capture();
}
static BOOL set_virtual_position(int x,int y,BOOL physical){
    POINT position;DWORD buttons;
    if(pointer_state(&position,&buttons)){
        position.x=x;position.y=y;
        if(!physical)LogicalToPhysicalPointForPerMonitorDPI(target,&position);
        pointer_position=position;return TRUE;
    }
    if(active()){SetLastError(ERROR_ACCESS_DENIED);return FALSE;}
    return physical?system_set_physical_cursor(x,y):system_set_cursor(x,y);
}
static BOOL WINAPI virtual_set_cursor(int x,int y){return set_virtual_position(x,y,set_cursor_api_shared);}
static BOOL WINAPI virtual_set_physical_cursor(int x,int y){return set_virtual_position(x,y,TRUE);}
static BOOL WINAPI virtual_clip_cursor(const RECT *rect){
    if(active())return TRUE;
    return system_clip_cursor(rect);
}
static HCURSOR WINAPI virtual_cursor_shape(void){
    POINT position;DWORD buttons;
    if(pointer_state(&position,&buttons)&&pointer_shape_assigned)return pointer_shape;
    return system_cursor_shape();
}
static HCURSOR WINAPI virtual_set_cursor_shape(HCURSOR shape){
    POINT position;DWORD buttons;
    if(pointer_state(&position,&buttons)){
        HCURSOR previous=pointer_shape_assigned?pointer_shape:system_cursor_shape();
        pointer_shape=shape;pointer_shape_assigned=TRUE;return previous;
    }
    return system_set_cursor_shape(shape);
}
static BOOL WINAPI virtual_cursor_info(PCURSORINFO info){
    BOOL result=system_cursor_info(info);POINT position;DWORD buttons;
    if(result&&info&&pointer_state(&position,&buttons)){
        info->ptScreenPos=position;
        if(pointer_shape_assigned){info->hCursor=pointer_shape;info->flags=pointer_shape?CURSOR_SHOWING:0;}
    }
    return result;
}
static UINT WINAPI guarded_send_input(UINT count,LPINPUT input,int size){
    if(active()){SetLastError(ERROR_ACCESS_DENIED);return 0;}
    return system_send_input(count,input,size);
}
static void WINAPI guarded_keyboard_event(BYTE key,BYTE scan,DWORD flags,ULONG_PTR extra){
    if(!active())system_keyboard_event(key,scan,flags,extra);
}
static void WINAPI guarded_mouse_event(DWORD flags,DWORD x,DWORD y,DWORD data,ULONG_PTR extra){
    if(!active())system_mouse_event(flags,x,y,data,extra);
}
/* Prevent background VMs / SDL / remote-desktop / game targets from installing global WH_KEYBOARD_LL or
   WH_MOUSE_LL grab hooks when receiving virtual WM_ACTIVATE/WM_SETFOCUS, which would otherwise swallow
   the user's host Esc/Ctrl keys globally even after the agent finishes. */
static BOOL is_global_ll_hook(int idHook,DWORD threadId){
    return (idHook==WH_KEYBOARD_LL||idHook==WH_MOUSE_LL)&&threadId==0;
}
static HHOOK WINAPI guarded_set_windows_hook_w(int idHook,HOOKPROC fn,HINSTANCE mod,DWORD threadId){
    if(is_global_ll_hook(idHook,threadId)&&(active()||zorder_guard())){
        InterlockedIncrement(&activation_blocks);
        SetLastError(ERROR_ACCESS_DENIED);
        return NULL;
    }
    return system_set_windows_hook_w(idHook,fn,mod,threadId);
}
static HHOOK WINAPI guarded_set_windows_hook_a(int idHook,HOOKPROC fn,HINSTANCE mod,DWORD threadId){
    if(is_global_ll_hook(idHook,threadId)&&(active()||zorder_guard())){
        InterlockedIncrement(&activation_blocks);
        SetLastError(ERROR_ACCESS_DENIED);
        return NULL;
    }
    return system_set_windows_hook_a(idHook,fn,mod,threadId);
}
static BOOL install_pointer_hooks(void){
#define POINTER_HOOK(name,replacement,original) { MH_STATUS status=MH_CreateHookApi(L"user32",name,(LPVOID)replacement,(LPVOID*)&original); if(status!=MH_OK){pointer_hook_error=__LINE__*100+(UINT)status;return FALSE;} }
    POINTER_HOOK("GetCursorPos",virtual_cursor,system_cursor);
    HMODULE user=GetModuleHandleW(L"user32");
    cursor_api_shared=GetProcAddress(user,"GetCursorPos")==GetProcAddress(user,"GetPhysicalCursorPos");
    if(cursor_api_shared)system_physical_cursor=system_cursor;
    else {POINTER_HOOK("GetPhysicalCursorPos",virtual_physical_cursor,system_physical_cursor);}
    POINTER_HOOK("GetMessagePos",virtual_message_position,system_message_position);
    POINTER_HOOK("GetKeyState",virtual_key_state,system_key_state);
    POINTER_HOOK("GetAsyncKeyState",virtual_async_key_state,system_async_key_state);
    POINTER_HOOK("GetKeyboardState",virtual_keyboard_state,system_keyboard_state);
    POINTER_HOOK("WindowFromPoint",virtual_window_point,system_window_point);
    FARPROC phys_win_pt=GetProcAddress(user,"WindowFromPhysicalPoint");
    window_point_api_shared=!phys_win_pt||GetProcAddress(user,"WindowFromPoint")==phys_win_pt;
    if(window_point_api_shared)system_window_physical_point=system_window_point;
    else {POINTER_HOOK("WindowFromPhysicalPoint",virtual_window_physical_point,system_window_physical_point);}
    POINTER_HOOK("EnumWindows",virtual_enum_windows,system_enum_windows);
    POINTER_HOOK("GetWindow",virtual_get_window,system_get_window);
    POINTER_HOOK("SetCapture",virtual_set_capture,system_set_capture);
    POINTER_HOOK("GetCapture",virtual_get_capture,system_get_capture);
    POINTER_HOOK("ReleaseCapture",virtual_release_capture,system_release_capture);
    POINTER_HOOK("SetCursorPos",virtual_set_cursor,system_set_cursor);
    set_cursor_api_shared=GetProcAddress(user,"SetCursorPos")==GetProcAddress(user,"SetPhysicalCursorPos");
    if(set_cursor_api_shared)system_set_physical_cursor=system_set_cursor;
    else {POINTER_HOOK("SetPhysicalCursorPos",virtual_set_physical_cursor,system_set_physical_cursor);}
    POINTER_HOOK("ClipCursor",virtual_clip_cursor,system_clip_cursor);
    POINTER_HOOK("GetCursor",virtual_cursor_shape,system_cursor_shape);
    POINTER_HOOK("SetCursor",virtual_set_cursor_shape,system_set_cursor_shape);
    POINTER_HOOK("GetCursorInfo",virtual_cursor_info,system_cursor_info);
    POINTER_HOOK("SendInput",guarded_send_input,system_send_input);
    POINTER_HOOK("keybd_event",guarded_keyboard_event,system_keyboard_event);
    POINTER_HOOK("mouse_event",guarded_mouse_event,system_mouse_event);
    POINTER_HOOK("SetWindowsHookExW",guarded_set_windows_hook_w,system_set_windows_hook_w);
    POINTER_HOOK("SetWindowsHookExA",guarded_set_windows_hook_a,system_set_windows_hook_a);
    POINTER_HOOK("TrackMouseEvent",virtual_track_mouse,system_track_mouse);
    POINTER_HOOK("TranslateMessage",virtual_translate_message,system_translate_message);
    POINTER_HOOK("GetForegroundWindow",virtual_get_foreground,system_foreground);
    POINTER_HOOK("GetActiveWindow",virtual_get_active,system_active);
    POINTER_HOOK("GetFocus",virtual_get_focus,system_focus);
#undef POINTER_HOOK
    return TRUE;
}
