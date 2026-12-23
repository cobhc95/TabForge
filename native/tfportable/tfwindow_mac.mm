// tfportable (macOS only): the windows plug-in editors open in. One NSWindow per plug-in; the plug-in puts its own NSView into the view tf_window_view
// returns (VST3 "NSView", CLAP "cocoa"). The managed side (AudioEngine/Editors/MacEditorHost.cs) owns the order of things: it closes the plug-in's view
// first and then the window, so the close button only raises a flag here. All sizes and places are points; places count from the top left of the main screen.
// Everything runs on the main thread of the process; a call from another thread answers 0.
#include "tfportable.h"

#import <Cocoa/Cocoa.h>

// Top-left origin, so an editor smaller than its window stays in the top left corner as on the other systems.
@interface TFEditorView : NSView
@end
@implementation TFEditorView
- (BOOL)isFlipped { return YES; }
@end

@interface TFEditorWindow : NSObject <NSWindowDelegate>
@property (strong) NSWindow* window;
@property (strong) TFEditorView* view;
@property BOOL closeAsked;
@property BOOL placed; // at the stored place; otherwise the window is centred until it is first shown
@property BOOL shown;
@end
@implementation TFEditorWindow
- (BOOL)windowShouldClose:(NSWindow*)sender
{
    self.closeAsked = YES;
    return NO;
}
@end

static CGFloat mainScreenTop (void)
{
    NSScreen* first = NSScreen.screens.firstObject;
    return first ? NSMaxY (first.frame) : 0;
}

// The middle of the main screen, a little high as macOS does it, with the title bar and the left edge always on the screen. Worked out here because
// NSWindow's own center kept the place of the first, provisional size.
static void centreWindow (NSWindow* window)
{
    NSScreen* first = NSScreen.screens.firstObject;
    if (!first)
        return;
    const NSRect area = first.visibleFrame;
    const NSSize size = window.frame.size;
    const CGFloat left = NSMinX (area) + MAX (0, (NSWidth (area) - size.width) / 2);
    const CGFloat top = NSMaxY (area) - MAX (0, (NSHeight (area) - size.height) / 3);
    [window setFrameTopLeftPoint:NSMakePoint (left, top)];
}

static TFEditorWindow* editorOf (void* window) { return (__bridge TFEditorWindow*)window; }

// The Edit commands reach text fields in an editor through the menu bar's shortcuts, so a program without one cannot paste a serial number or a preset name.
static NSMenu* editorMenu (void)
{
    NSMenu* bar = [[NSMenu alloc] init];
    NSMenuItem* app = [bar addItemWithTitle:@"" action:nil keyEquivalent:@""];
    app.submenu = [[NSMenu alloc] init];
    NSMenuItem* edit = [bar addItemWithTitle:@"Edit" action:nil keyEquivalent:@""];
    edit.submenu = [[NSMenu alloc] initWithTitle:@"Edit"];
    [edit.submenu addItemWithTitle:@"Undo" action:@selector (undo:) keyEquivalent:@"z"];
    [edit.submenu addItemWithTitle:@"Redo" action:@selector (redo:) keyEquivalent:@"Z"];
    [edit.submenu addItem:[NSMenuItem separatorItem]];
    [edit.submenu addItemWithTitle:@"Cut" action:@selector (cut:) keyEquivalent:@"x"];
    [edit.submenu addItemWithTitle:@"Copy" action:@selector (copy:) keyEquivalent:@"c"];
    [edit.submenu addItemWithTitle:@"Paste" action:@selector (paste:) keyEquivalent:@"v"];
    [edit.submenu addItemWithTitle:@"Select All" action:@selector (selectAll:) keyEquivalent:@"a"];
    NSMenuItem* window = [bar addItemWithTitle:@"Window" action:nil keyEquivalent:@""];
    window.submenu = [[NSMenu alloc] initWithTitle:@"Window"];
    [window.submenu addItemWithTitle:@"Close" action:@selector (performClose:) keyEquivalent:@"w"];
    return bar;
}

static bool applicationStarted = false;

extern "C" {

TF_API int tf_window_begin (void)
{
    if (!NSThread.isMainThread)
        return 0;
    if (applicationStarted)
        return 1;
    @autoreleasepool
    {
        @try
        {
            [NSApplication sharedApplication];
            // Accessory: the engine is TabForge's helper process, so it gets windows but no icon of its own in the Dock.
            [NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];
            if (!NSApp.mainMenu)
                NSApp.mainMenu = editorMenu ();
            [NSApp finishLaunching];
            applicationStarted = true;
        }
        @catch (NSException*)
        {
            return 0;
        }
    }
    return 1;
}

TF_API void* tf_window_open (const char* title, int width, int height, int dark, int onTop, int hasPlace, int x, int y)
{
    if (!tf_window_begin ())
        return nullptr;
    @autoreleasepool
    {
        @try
        {
            const NSRect content = NSMakeRect (0, 0, width, height);
            NSWindow* window = [[NSWindow alloc] initWithContentRect:content
                                                           styleMask:NSWindowStyleMaskTitled | NSWindowStyleMaskClosable | NSWindowStyleMaskMiniaturizable | NSWindowStyleMaskResizable
                                                             backing:NSBackingStoreBuffered
                                                               defer:NO];
            if (!window)
                return nullptr;
            window.releasedWhenClosed = NO;
            window.title = (title ? [NSString stringWithUTF8String:title] : nil) ?: @"";
            window.tabbingMode = NSWindowTabbingModeDisallowed;
            if (dark)
                window.appearance = [NSAppearance appearanceNamed:NSAppearanceNameDarkAqua];
            if (onTop)
                window.level = NSFloatingWindowLevel;
            TFEditorWindow* editor = [[TFEditorWindow alloc] init];
            editor.window = window;
            editor.view = [[TFEditorView alloc] initWithFrame:content];
            window.contentView = editor.view;
            window.delegate = editor;
            centreWindow (window);
            if (hasPlace)
            {
                const NSPoint topLeft = NSMakePoint (x, mainScreenTop () - y);
                // Only where the title bar can be reached: a screen may have gone since the place was stored.
                for (NSScreen* screen in NSScreen.screens)
                    if (NSPointInRect (NSMakePoint (topLeft.x + 40, topLeft.y - 10), screen.visibleFrame))
                    {
                        [window setFrameTopLeftPoint:topLeft];
                        editor.placed = YES;
                        break;
                    }
            }
            return (void*)CFBridgingRetain (editor);
        }
        @catch (NSException*)
        {
            return nullptr;
        }
    }
}

TF_API void* tf_window_view (void* window) { return window ? (__bridge void*)editorOf (window).view : nullptr; }

TF_API void tf_window_show (void* window)
{
    if (!window)
        return;
    @autoreleasepool
    {
        editorOf (window).shown = YES;
        [editorOf (window).window makeKeyAndOrderFront:nil];
        [NSApp activateIgnoringOtherApps:YES];
    }
}

TF_API void tf_window_size (void* window, int width, int height)
{
    if (!window)
        return;
    @autoreleasepool
    {
        // Grows and shrinks from the bottom right: the title bar stays where the user put it.
        NSWindow* target = editorOf (window).window;
        const NSRect before = target.frame;
        NSRect frame = [target frameRectForContentRect:NSMakeRect (0, 0, width, height)];
        frame.origin = NSMakePoint (before.origin.x, NSMaxY (before) - frame.size.height);
        [target setFrame:frame display:YES];
        if (!editorOf (window).shown && !editorOf (window).placed)
            centreWindow (target); // its real size is known only now
    }
}

TF_API int tf_window_state (void* window, int* width, int* height, int* x, int* y)
{
    if (!window)
        return 1;
    @autoreleasepool
    {
        TFEditorWindow* editor = editorOf (window);
        const NSSize content = editor.view.frame.size;
        const NSRect frame = editor.window.frame;
        *width = (int)lround (content.width);
        *height = (int)lround (content.height);
        *x = (int)lround (frame.origin.x);
        *y = (int)lround (mainScreenTop () - NSMaxY (frame));
        return editor.closeAsked ? 1 : 0;
    }
}

TF_API void tf_window_ask_close (void* window)
{
    if (!window)
        return;
    @autoreleasepool { [editorOf (window).window performClose:nil]; }
}

TF_API void tf_window_close (void* window)
{
    if (!window)
        return;
    @autoreleasepool
    {
        TFEditorWindow* editor = (TFEditorWindow*)CFBridgingRelease (window);
        editor.window.delegate = nil;
        [editor.window orderOut:nil];
        [editor.window close];
        editor.window = nil;
        editor.view = nil;
    }
}

TF_API void tf_window_pump (int waitMilliseconds)
{
    if (!NSThread.isMainThread)
        return;
    @autoreleasepool
    {
        const double wait = waitMilliseconds > 0 ? waitMilliseconds / 1000.0 : 0;
        if (!applicationStarted)
        {
            // No window yet: only the main run loop, which plug-ins use for their timers and messages.
            if (CFRunLoopRunInMode (kCFRunLoopDefaultMode, wait, true) == kCFRunLoopRunFinished && wait > 0)
                [NSThread sleepForTimeInterval:wait];
            return;
        }
        NSDate* until = [NSDate dateWithTimeIntervalSinceNow:wait];
        for (int handled = 0; handled < 200; ++handled)
        {
            NSEvent* event = [NSApp nextEventMatchingMask:NSEventMaskAny untilDate:until inMode:NSDefaultRunLoopMode dequeue:YES];
            if (!event)
                break;
            [NSApp sendEvent:event];
            until = NSDate.distantPast; // the rest of the queue without waiting
        }
        [NSApp updateWindows];
    }
}

} // extern "C"
