#import <Cocoa/Cocoa.h>
#import <CoreGraphics/CoreGraphics.h>
#import <Security/Security.h>
#import <UniformTypeIdentifiers/UniformTypeIdentifiers.h>
#import <UserNotifications/UserNotifications.h>
#import <WebKit/WebKit.h>

#include <stdint.h>
#include <stdlib.h>
#include <string.h>

// ============================================================================
// C ABI Types (must match MailChecker.Mac/Native/MacNative.cs exactly)
// ============================================================================

typedef void (*McMacVoidCallback)(void);
typedef void (*McMacIntCallback)(int32_t value);
typedef int32_t (*McMacBoolCallback)(void);
typedef void (*McMacStringCallback)(const char *valueUtf8);
typedef void (*McMacScriptMessageCallback)(const char *sourceUrlUtf8, const char *bodyUtf8);
typedef int32_t (*McMacUrlPolicyCallback)(const char *urlUtf8);
typedef void (*McMacDispatchCallback)(void *ctx);
typedef void (*McMacFileDialogCallback)(const char *pathUtf8, void *ctx);
typedef void (*McMacNotifyResultCallback)(int32_t ok, const char *errorUtf8, void *ctx);

typedef int32_t (*McMacSchemeRequestCallback)(
    const char *urlUtf8,
    uint8_t **outBytes,
    int32_t *outLength,
    char **outContentTypeUtf8,
    int32_t *outStatusCode);

typedef struct {
    McMacVoidCallback on_launched;
    McMacVoidCallback on_activate;
    McMacVoidCallback on_quit_requested;
    McMacVoidCallback on_settings_shortcut;
    McMacIntCallback on_status_click;          // 0 = left, 1 = right/ctrl, 2 = middle
    McMacIntCallback on_menu_item_clicked;
    McMacIntCallback on_appearance_changed;    // 1 = dark menu bar, 0 = light menu bar
    McMacBoolCallback on_window_should_close;  // 1 = allow close, 0 = keep hidden
    McMacScriptMessageCallback on_script_message;
    McMacSchemeRequestCallback on_scheme_request;
    McMacUrlPolicyCallback on_navigation_policy;
    McMacUrlPolicyCallback on_response_policy;
    McMacVoidCallback on_web_process_terminated;
    McMacVoidCallback on_fallback_retry;
    McMacVoidCallback on_fallback_quit;
    McMacStringCallback on_notification_clicked;
} McMacAppCallbacks;

typedef struct {
    int32_t item_id;
    int32_t parent_id;
    const char *label;
    const char *badge;
    const uint8_t *icon_rgba;
    int32_t icon_size;
    double icon_point_size;
    int32_t is_separator;
    int32_t enabled;
    int32_t checked;
    int32_t bold;
    int32_t is_error;
    int32_t has_submenu;
} McMacMenuItem;

// ============================================================================
// Helpers
// ============================================================================

static void *kStatusBarAppearanceContext = &kStatusBarAppearanceContext;

static NSString *McStringFromUtf8(const char *utf8) {
    if (utf8 == NULL) {
        return @"";
    }
    NSString *s = [NSString stringWithUTF8String:utf8];
    return s != nil ? s : @"";
}

static char *McDupUtf8(NSString *str) {
    if (str == nil) {
        return NULL;
    }
    const char *utf8 = [str UTF8String];
    if (utf8 == NULL) {
        return NULL;
    }
    return strdup(utf8);
}

static void McSecureZero(void *ptr, size_t len) {
    if (ptr == NULL || len == 0) {
        return;
    }
    volatile uint8_t *p = (volatile uint8_t *)ptr;
    while (len-- > 0) {
        *p++ = 0;
    }
}

static NSImage *McCreateImageFromStraightRgba(
    const uint8_t *rgba,
    int32_t width,
    int32_t height,
    double pointWidth,
    double pointHeight,
    BOOL isTemplate) {
    if (rgba == NULL || width <= 0 || height <= 0) {
        return nil;
    }

    NSBitmapImageRep *rep = [[NSBitmapImageRep alloc]
        initWithBitmapDataPlanes:NULL
                      pixelsWide:width
                      pixelsHigh:height
                   bitsPerSample:8
                 samplesPerPixel:4
                        hasAlpha:YES
                        isPlanar:NO
                  colorSpaceName:NSCalibratedRGBColorSpace
                     bytesPerRow:(NSInteger)width * 4
                    bitsPerPixel:32];
    if (rep == nil) {
        return nil;
    }

    uint8_t *dst = [rep bitmapData];
    size_t pixelCount = (size_t)width * (size_t)height;
    for (size_t i = 0; i < pixelCount; i++) {
        size_t off = i * 4;
        uint32_t a = rgba[off + 3];
        if (a == 0) {
            dst[off] = 0;
            dst[off + 1] = 0;
            dst[off + 2] = 0;
            dst[off + 3] = 0;
        } else if (a == 255) {
            dst[off] = rgba[off];
            dst[off + 1] = rgba[off + 1];
            dst[off + 2] = rgba[off + 2];
            dst[off + 3] = 255;
        } else {
            // AppKit bitmap backing stores expect premultiplied alpha.
            dst[off] = (uint8_t)((rgba[off] * a + 127) / 255);
            dst[off + 1] = (uint8_t)((rgba[off + 1] * a + 127) / 255);
            dst[off + 2] = (uint8_t)((rgba[off + 2] * a + 127) / 255);
            dst[off + 3] = (uint8_t)a;
        }
    }

    NSImage *image = [[NSImage alloc] initWithSize:NSMakeSize(pointWidth, pointHeight)];
    [image addRepresentation:rep];
    [image setTemplate:isTemplate];
    return image;
}

static NSColor *McColorForSkin(int32_t skinCode) {
    // 0 = Black, 1 = White, 2 = Dark
    if (skinCode == 1) {
        return [NSColor colorWithSRGBRed:(250.0 / 255.0) green:(250.0 / 255.0) blue:(250.0 / 255.0) alpha:1.0];
    }
    if (skinCode == 2) {
        return [NSColor colorWithSRGBRed:(45.0 / 255.0) green:(45.0 / 255.0) blue:(43.0 / 255.0) alpha:1.0];
    }
    return [NSColor colorWithSRGBRed:(9.0 / 255.0) green:(9.0 / 255.0) blue:(11.0 / 255.0) alpha:1.0];
}

// ============================================================================
// Filtered WKWebView Subclass (context menu only for text editing actions)
// ============================================================================

@interface McMacWebView : WKWebView
@end

@implementation McMacWebView

- (void)willOpenMenu:(NSMenu *)menu withEvent:(NSEvent *)event {
    [super willOpenMenu:menu withEvent:event];

    NSMutableArray<NSMenuItem *> *kept = [NSMutableArray array];
    for (NSMenuItem *item in menu.itemArray) {
        SEL act = item.action;
        if (act == @selector(cut:) ||
            act == @selector(copy:) ||
            act == @selector(paste:) ||
            act == @selector(selectAll:) ||
            act == @selector(undo:) ||
            act == @selector(redo:)) {
            [kept addObject:item];
        }
    }

    [menu removeAllItems];
    for (NSMenuItem *item in kept) {
        [menu addItem:item];
    }
}

@end

// ============================================================================
// Host Controller
// ============================================================================

@interface McMacHostController : NSObject <
    NSApplicationDelegate,
    NSWindowDelegate,
    NSMenuDelegate,
    WKScriptMessageHandler,
    WKURLSchemeHandler,
    WKNavigationDelegate,
    WKUIDelegate,
    UNUserNotificationCenterDelegate>

@property (nonatomic, assign) McMacAppCallbacks callbacks;
@property (nonatomic, copy) NSString *appName;
@property (nonatomic, copy) NSString *cspHeader;

@property (nonatomic, strong) NSStatusItem *statusItem;
@property (nonatomic, strong) id middleClickMonitor;
@property (nonatomic, assign) BOOL observingAppearance;

@property (nonatomic, strong) NSWindow *window;
@property (nonatomic, strong) NSView *rootView;
@property (nonatomic, strong) McMacWebView *webView;
@property (nonatomic, strong) WKUserContentController *userContentController;
@property (nonatomic, strong) NSHashTable<id<WKURLSchemeTask>> *activeSchemeTasks;
@property (nonatomic, strong) NSView *fallbackView;
@property (nonatomic, assign) int32_t currentSkin;

@property (nonatomic, assign) BOOL notificationsAvailable;
@property (nonatomic, assign) BOOL notificationsAuthRequested;

// Main menu references for live EN/RU localization
@property (nonatomic, strong) NSMenuItem *appMenuRootItem;
@property (nonatomic, strong) NSMenuItem *settingsMenuItem;
@property (nonatomic, strong) NSMenuItem *hideMenuItem;
@property (nonatomic, strong) NSMenuItem *quitMenuItem;
@property (nonatomic, strong) NSMenuItem *editMenuRootItem;
@property (nonatomic, strong) NSMenuItem *undoMenuItem;
@property (nonatomic, strong) NSMenuItem *redoMenuItem;
@property (nonatomic, strong) NSMenuItem *cutMenuItem;
@property (nonatomic, strong) NSMenuItem *editCopyMenuItem;
@property (nonatomic, strong) NSMenuItem *pasteMenuItem;
@property (nonatomic, strong) NSMenuItem *selectAllMenuItem;
@property (nonatomic, strong) NSMenuItem *windowMenuRootItem;
@property (nonatomic, strong) NSMenuItem *minimizeMenuItem;
@property (nonatomic, strong) NSMenuItem *closeMenuItem;

@end

static McMacHostController *gHost = nil;

@implementation McMacHostController

- (instancetype)init {
    self = [super init];
    if (self != nil) {
        _appName = @"Mail Checker";
        _cspHeader = @"default-src 'none'; script-src 'self'; style-src 'self' 'unsafe-inline'; img-src 'self' data:; font-src 'self'; connect-src 'none'; media-src 'none'; object-src 'none'; frame-src 'none'; worker-src 'none'; child-src 'none'; form-action 'none'; base-uri 'none'; frame-ancestors 'none'";
        _activeSchemeTasks = [NSHashTable hashTableWithOptions:(NSPointerFunctionsStrongMemory | NSPointerFunctionsObjectPointerPersonality)];
    }
    return self;
}

- (void)buildMainMenu {
    NSMenu *mainMenu = [[NSMenu alloc] initWithTitle:@""];

    // App menu
    self.appMenuRootItem = [[NSMenuItem alloc] initWithTitle:self.appName action:nil keyEquivalent:@""];
    NSMenu *appMenu = [[NSMenu alloc] initWithTitle:self.appName];
    self.settingsMenuItem = [[NSMenuItem alloc] initWithTitle:@"Settings…" action:@selector(onSettingsMenuAction:) keyEquivalent:@","];
    self.settingsMenuItem.target = self;
    [appMenu addItem:self.settingsMenuItem];
    [appMenu addItem:[NSMenuItem separatorItem]];
    self.hideMenuItem = [[NSMenuItem alloc] initWithTitle:@"Hide Mail Checker" action:@selector(hide:) keyEquivalent:@"h"];
    [appMenu addItem:self.hideMenuItem];
    [appMenu addItem:[NSMenuItem separatorItem]];
    self.quitMenuItem = [[NSMenuItem alloc] initWithTitle:@"Quit Mail Checker" action:@selector(terminate:) keyEquivalent:@"q"];
    [appMenu addItem:self.quitMenuItem];
    [self.appMenuRootItem setSubmenu:appMenu];
    [mainMenu addItem:self.appMenuRootItem];

    // Edit menu (required for Cmd+C/V/X/A/Z in WKWebView inputs)
    self.editMenuRootItem = [[NSMenuItem alloc] initWithTitle:@"Edit" action:nil keyEquivalent:@""];
    NSMenu *editMenu = [[NSMenu alloc] initWithTitle:@"Edit"];
    self.undoMenuItem = [[NSMenuItem alloc] initWithTitle:@"Undo" action:@selector(undo:) keyEquivalent:@"z"];
    [editMenu addItem:self.undoMenuItem];
    self.redoMenuItem = [[NSMenuItem alloc] initWithTitle:@"Redo" action:@selector(redo:) keyEquivalent:@"Z"];
    [editMenu addItem:self.redoMenuItem];
    [editMenu addItem:[NSMenuItem separatorItem]];
    self.cutMenuItem = [[NSMenuItem alloc] initWithTitle:@"Cut" action:@selector(cut:) keyEquivalent:@"x"];
    [editMenu addItem:self.cutMenuItem];
    self.editCopyMenuItem = [[NSMenuItem alloc] initWithTitle:@"Copy" action:@selector(copy:) keyEquivalent:@"c"];
    [editMenu addItem:self.editCopyMenuItem];
    self.pasteMenuItem = [[NSMenuItem alloc] initWithTitle:@"Paste" action:@selector(paste:) keyEquivalent:@"v"];
    [editMenu addItem:self.pasteMenuItem];
    self.selectAllMenuItem = [[NSMenuItem alloc] initWithTitle:@"Select All" action:@selector(selectAll:) keyEquivalent:@"a"];
    [editMenu addItem:self.selectAllMenuItem];
    [self.editMenuRootItem setSubmenu:editMenu];
    [mainMenu addItem:self.editMenuRootItem];

    // Window menu
    self.windowMenuRootItem = [[NSMenuItem alloc] initWithTitle:@"Window" action:nil keyEquivalent:@""];
    NSMenu *windowMenu = [[NSMenu alloc] initWithTitle:@"Window"];
    self.minimizeMenuItem = [[NSMenuItem alloc] initWithTitle:@"Minimize" action:@selector(performMiniaturize:) keyEquivalent:@"m"];
    [windowMenu addItem:self.minimizeMenuItem];
    self.closeMenuItem = [[NSMenuItem alloc] initWithTitle:@"Close Window" action:@selector(performClose:) keyEquivalent:@"w"];
    [windowMenu addItem:self.closeMenuItem];
    [self.windowMenuRootItem setSubmenu:windowMenu];
    [mainMenu addItem:self.windowMenuRootItem];

    [NSApp setMainMenu:mainMenu];
    [NSApp setWindowsMenu:windowMenu];
}

- (void)setupNotifications {
    self.notificationsAvailable = NO;
    NSString *bundleId = [[NSBundle mainBundle] bundleIdentifier];
    if (bundleId == nil || bundleId.length == 0) {
        return;
    }

    @try {
        UNUserNotificationCenter *center = [UNUserNotificationCenter currentNotificationCenter];
        if (center != nil) {
            center.delegate = self;
            self.notificationsAvailable = YES;
        }
    } @catch (NSException *exception) {
        (void)exception;
        self.notificationsAvailable = NO;
    }
}

- (void)onSettingsMenuAction:(id)sender {
    (void)sender;
    if (self.callbacks.on_settings_shortcut != NULL) {
        self.callbacks.on_settings_shortcut();
    } else if (self.callbacks.on_activate != NULL) {
        self.callbacks.on_activate();
    }
}

// NSApplicationDelegate
- (void)applicationDidFinishLaunching:(NSNotification *)notification {
    (void)notification;
    if (self.callbacks.on_launched != NULL) {
        self.callbacks.on_launched();
    }
}

- (BOOL)applicationShouldHandleReopen:(NSApplication *)sender hasVisibleWindows:(BOOL)flag {
    (void)sender;
    (void)flag;
    if (self.callbacks.on_activate != NULL) {
        self.callbacks.on_activate();
    }
    return YES;
}

- (NSApplicationTerminateReply)applicationShouldTerminate:(NSApplication *)sender {
    (void)sender;
    if (self.callbacks.on_quit_requested != NULL) {
        self.callbacks.on_quit_requested();
        return NSTerminateCancel;
    }
    return NSTerminateNow;
}

// NSStatusItem click & appearance observation
- (void)onStatusBarButtonClicked:(id)sender {
    (void)sender;
    if (self.callbacks.on_status_click == NULL) {
        return;
    }

    NSEvent *event = [NSApp currentEvent];
    int32_t kind = 0; // left click
    if (event != nil) {
        if (event.type == NSEventTypeRightMouseUp ||
            (event.modifierFlags & NSEventModifierFlagControl) != 0) {
            kind = 1; // right / control click
        } else if (event.type == NSEventTypeOtherMouseUp && event.buttonNumber == 2) {
            kind = 2; // middle click
        }
    }

    self.callbacks.on_status_click(kind);
}

- (void)onMenuItemClicked:(NSMenuItem *)sender {
    if (self.callbacks.on_menu_item_clicked != NULL) {
        self.callbacks.on_menu_item_clicked((int32_t)sender.tag);
    }
}

- (void)menuDidClose:(NSMenu *)menu {
    (void)menu;
    if (self.statusItem != nil) {
        self.statusItem.menu = nil;
        self.statusItem.button.highlighted = NO;
    }
}

- (BOOL)isDarkStatusBarAppearance {
    NSAppearance *appearance = self.statusItem.button.effectiveAppearance ?: [NSApp effectiveAppearance];
    if (appearance == nil) {
        return YES;
    }
    NSAppearanceName best = [appearance bestMatchFromAppearancesWithNames:@[
        NSAppearanceNameAqua,
        NSAppearanceNameDarkAqua
    ]];
    return [best isEqualToString:NSAppearanceNameDarkAqua];
}

- (void)observeValueForKeyPath:(NSString *)keyPath
                      ofObject:(id)object
                        change:(NSDictionary<NSKeyValueChangeKey, id> *)change
                       context:(void *)context {
    (void)keyPath;
    (void)object;
    (void)change;
    if (context == kStatusBarAppearanceContext) {
        if (self.callbacks.on_appearance_changed != NULL) {
            self.callbacks.on_appearance_changed([self isDarkStatusBarAppearance] ? 1 : 0);
        }
        return;
    }
    [super observeValueForKeyPath:keyPath ofObject:object change:change context:context];
}

// NSWindowDelegate
- (BOOL)windowShouldClose:(NSWindow *)sender {
    (void)sender;
    if (self.callbacks.on_window_should_close != NULL) {
        int32_t allowClose = self.callbacks.on_window_should_close();
        if (allowClose == 0) {
            [self.window orderOut:nil];
            [NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];
            return NO;
        }
    }
    return YES;
}

// WKScriptMessageHandler
- (void)userContentController:(WKUserContentController *)userContentController
      didReceiveScriptMessage:(WKScriptMessage *)message {
    (void)userContentController;
    if (self.callbacks.on_script_message == NULL || message == nil) {
        return;
    }

    if (!message.frameInfo.isMainFrame) {
        return;
    }

    if (![message.body isKindOfClass:[NSString class]]) {
        return;
    }

    NSString *sourceUrl = message.frameInfo.request.URL.absoluteString;
    if (sourceUrl == nil || sourceUrl.length == 0) {
        sourceUrl = message.webView.URL.absoluteString;
    }
    NSString *body = (NSString *)message.body;
    self.callbacks.on_script_message(
        sourceUrl != nil ? [sourceUrl UTF8String] : "",
        [body UTF8String]);
}

// WKURLSchemeHandler
- (void)webView:(WKWebView *)webView startURLSchemeTask:(id<WKURLSchemeTask>)urlSchemeTask {
    (void)webView;
    [self.activeSchemeTasks addObject:urlSchemeTask];

    NSString *urlStr = urlSchemeTask.request.URL.absoluteString ?: @"";
    if (self.callbacks.on_scheme_request == NULL) {
        NSError *err = [NSError errorWithDomain:NSURLErrorDomain code:NSURLErrorUnsupportedURL userInfo:nil];
        if ([self.activeSchemeTasks containsObject:urlSchemeTask]) {
            [self.activeSchemeTasks removeObject:urlSchemeTask];
            [urlSchemeTask didFailWithError:err];
        }
        return;
    }

    uint8_t *bytes = NULL;
    int32_t length = 0;
    char *contentType = NULL;
    int32_t statusCode = 404;

    int32_t ok = self.callbacks.on_scheme_request(
        [urlStr UTF8String],
        &bytes,
        &length,
        &contentType,
        &statusCode);

    if (![self.activeSchemeTasks containsObject:urlSchemeTask]) {
        if (bytes != NULL) free(bytes);
        if (contentType != NULL) free(contentType);
        return;
    }

    if (ok == 0 || statusCode != 200 || bytes == NULL || length < 0) {
        NSString *mime = contentType != NULL ? McStringFromUtf8(contentType) : @"text/plain; charset=utf-8";
        NSDictionary<NSString *, NSString *> *errHeaders = @{
            @"Content-Type": mime,
            @"X-Content-Type-Options": @"nosniff",
            @"Cache-Control": @"no-store",
            @"Content-Length": @"0"
        };
        NSHTTPURLResponse *resp = [[NSHTTPURLResponse alloc]
            initWithURL:urlSchemeTask.request.URL
             statusCode:(statusCode > 0 ? statusCode : 404)
            HTTPVersion:@"HTTP/1.1"
           headerFields:errHeaders];
        [self.activeSchemeTasks removeObject:urlSchemeTask];
        if (resp != nil) {
            [urlSchemeTask didReceiveResponse:resp];
            [urlSchemeTask didFinish];
        } else {
            NSError *err = [NSError errorWithDomain:NSURLErrorDomain code:NSURLErrorFileDoesNotExist userInfo:nil];
            [urlSchemeTask didFailWithError:err];
        }
        if (bytes != NULL) free(bytes);
        if (contentType != NULL) free(contentType);
        return;
    }

    NSData *payload = [NSData dataWithBytesNoCopy:bytes length:(NSUInteger)length freeWhenDone:YES];
    NSString *mime = contentType != NULL ? McStringFromUtf8(contentType) : @"application/octet-stream";
    if (contentType != NULL) {
        free(contentType);
    }

    // Mirror only our own custom scheme origin (or "null" for ES module fetches on custom schemes).
    NSString *reqOrigin = urlSchemeTask.request.allHTTPHeaderFields[@"Origin"];
    NSString *allowOrigin = @"mailchecker://app.mailchecker.local";
    if ([reqOrigin isEqualToString:@"null"] ||
        [reqOrigin caseInsensitiveCompare:@"mailchecker://app.mailchecker.local"] == NSOrderedSame) {
        allowOrigin = reqOrigin;
    }

    NSDictionary<NSString *, NSString *> *headers = @{
        @"Content-Type": mime,
        @"Content-Length": [NSString stringWithFormat:@"%lu", (unsigned long)payload.length],
        @"X-Content-Type-Options": @"nosniff",
        @"Cache-Control": @"no-store",
        @"Referrer-Policy": @"no-referrer",
        @"Content-Security-Policy": self.cspHeader,
        @"Access-Control-Allow-Origin": allowOrigin
    };

    NSHTTPURLResponse *response = [[NSHTTPURLResponse alloc]
        initWithURL:urlSchemeTask.request.URL
         statusCode:200
        HTTPVersion:@"HTTP/1.1"
       headerFields:headers];

    [self.activeSchemeTasks removeObject:urlSchemeTask];
    if (response != nil) {
        [urlSchemeTask didReceiveResponse:response];
        [urlSchemeTask didReceiveData:payload];
        [urlSchemeTask didFinish];
    } else {
        NSError *err = [NSError errorWithDomain:NSURLErrorDomain code:NSURLErrorCannotDecodeRawData userInfo:nil];
        [urlSchemeTask didFailWithError:err];
    }
}

- (void)webView:(WKWebView *)webView stopURLSchemeTask:(id<WKURLSchemeTask>)urlSchemeTask {
    (void)webView;
    [self.activeSchemeTasks removeObject:urlSchemeTask];
}

// WKNavigationDelegate
- (void)webView:(WKWebView *)webView
decidePolicyForNavigationAction:(WKNavigationAction *)navigationAction
decisionHandler:(void (^)(WKNavigationActionPolicy))decisionHandler {
    (void)webView;
    if (navigationAction.targetFrame == nil || !navigationAction.targetFrame.isMainFrame) {
        decisionHandler(WKNavigationActionPolicyCancel);
        return;
    }

    NSString *urlStr = navigationAction.request.URL.absoluteString ?: @"";
    BOOL allowed = self.callbacks.on_navigation_policy != NULL &&
                   self.callbacks.on_navigation_policy([urlStr UTF8String]) != 0;
    decisionHandler(allowed ? WKNavigationActionPolicyAllow : WKNavigationActionPolicyCancel);
}

- (void)webView:(WKWebView *)webView
decidePolicyForNavigationResponse:(WKNavigationResponse *)navigationResponse
decisionHandler:(void (^)(WKNavigationResponsePolicy))decisionHandler {
    (void)webView;
    if (!navigationResponse.canShowMIMEType) {
        decisionHandler(WKNavigationResponsePolicyCancel);
        return;
    }

    NSString *urlStr = navigationResponse.response.URL.absoluteString ?: @"";
    BOOL allowed = self.callbacks.on_response_policy != NULL &&
                   self.callbacks.on_response_policy([urlStr UTF8String]) != 0;
    decisionHandler(allowed ? WKNavigationResponsePolicyAllow : WKNavigationResponsePolicyCancel);
}

- (void)webViewWebContentProcessDidTerminate:(WKWebView *)webView {
    (void)webView;
    if (self.callbacks.on_web_process_terminated != NULL) {
        self.callbacks.on_web_process_terminated();
    }
}

// WKUIDelegate (block popups, JS alerts/confirms/prompts, and media capture)
- (WKWebView *)webView:(WKWebView *)webView
createWebViewWithConfiguration:(WKWebViewConfiguration *)configuration
   forNavigationAction:(WKNavigationAction *)navigationAction
        windowFeatures:(WKWindowFeatures *)windowFeatures {
    (void)webView;
    (void)configuration;
    (void)navigationAction;
    (void)windowFeatures;
    return nil;
}

- (void)webView:(WKWebView *)webView
runJavaScriptAlertPanelWithMessage:(NSString *)message
initiatedByFrame:(WKFrameInfo *)frame
completionHandler:(void (^)(void))completionHandler {
    (void)webView;
    (void)message;
    (void)frame;
    completionHandler();
}

- (void)webView:(WKWebView *)webView
runJavaScriptConfirmPanelWithMessage:(NSString *)message
initiatedByFrame:(WKFrameInfo *)frame
completionHandler:(void (^)(BOOL))completionHandler {
    (void)webView;
    (void)message;
    (void)frame;
    completionHandler(NO);
}

- (void)webView:(WKWebView *)webView
runJavaScriptTextInputPanelWithPrompt:(NSString *)prompt
defaultText:(NSString *)defaultText
initiatedByFrame:(WKFrameInfo *)frame
completionHandler:(void (^)(NSString * _Nullable))completionHandler {
    (void)webView;
    (void)prompt;
    (void)defaultText;
    (void)frame;
    completionHandler(nil);
}

- (void)webView:(WKWebView *)webView
requestMediaCapturePermissionForOrigin:(WKSecurityOrigin *)origin
initiatedByFrame:(WKFrameInfo *)frame
type:(WKMediaCaptureType)type
decisionHandler:(void (^)(WKPermissionDecision))decisionHandler {
    (void)webView;
    (void)origin;
    (void)frame;
    (void)type;
    decisionHandler(WKPermissionDecisionDeny);
}

// UNUserNotificationCenterDelegate
- (void)userNotificationCenter:(UNUserNotificationCenter *)center
       willPresentNotification:(UNNotification *)notification
         withCompletionHandler:(void (^)(UNNotificationPresentationOptions))completionHandler {
    (void)center;
    (void)notification;
    // Sound is played independently via NSSound so SoundEnabled/SystemNotificationsEnabled stay decoupled.
    completionHandler(UNNotificationPresentationOptionBanner | UNNotificationPresentationOptionList);
}

- (void)userNotificationCenter:(UNUserNotificationCenter *)center
didReceiveNotificationResponse:(UNNotificationResponse *)response
         withCompletionHandler:(void (^)(void))completionHandler {
    (void)center;
    if ([response.actionIdentifier isEqualToString:UNNotificationDefaultActionIdentifier] &&
        self.callbacks.on_notification_clicked != NULL) {
        id rawUrl = response.notification.request.content.userInfo[@"webmailUrl"];
        const char *urlUtf8 = [rawUrl isKindOfClass:[NSString class]] ? [(NSString *)rawUrl UTF8String] : "";
        self.callbacks.on_notification_clicked(urlUtf8);
    }
    completionHandler();
}

// Fallback actions
- (void)onFallbackRetryClicked:(id)sender {
    (void)sender;
    if (self.callbacks.on_fallback_retry != NULL) {
        self.callbacks.on_fallback_retry();
    }
}

- (void)onFallbackQuitClicked:(id)sender {
    (void)sender;
    if (self.callbacks.on_fallback_quit != NULL) {
        self.callbacks.on_fallback_quit();
    }
}

@end

// ============================================================================
// Exported C API
// ============================================================================

__attribute__((visibility("default")))
void *mc_mac_alloc(int32_t size) {
    size_t allocSize = size > 0 ? (size_t)size : 1;
    return malloc(allocSize);
}

__attribute__((visibility("default")))
void mc_mac_free(void *ptr) {
    if (ptr != NULL) {
        free(ptr);
    }
}

__attribute__((visibility("default")))
void mc_mac_secure_free(void *ptr, int32_t length) {
    if (ptr != NULL) {
        if (length > 0) {
            McSecureZero(ptr, (size_t)length);
        }
        free(ptr);
    }
}

__attribute__((visibility("default")))
int32_t mc_mac_is_main_thread(void) {
    return [NSThread isMainThread] ? 1 : 0;
}

__attribute__((visibility("default")))
void mc_mac_dispatch_main(McMacDispatchCallback callback, void *ctx) {
    if (callback == NULL) {
        return;
    }
    dispatch_async(dispatch_get_main_queue(), ^{
        @autoreleasepool {
            callback(ctx);
        }
    });
}

__attribute__((visibility("default")))
int32_t mc_mac_app_init(
    const McMacAppCallbacks *callbacks,
    const char *appNameUtf8,
    const char *cspHeaderUtf8,
    const uint8_t *appIconRgba,
    int32_t appIconWidth,
    int32_t appIconHeight) {
    @autoreleasepool {
        [NSApplication sharedApplication];
        if (NSApp == nil) {
            return 0;
        }

        gHost = [[McMacHostController alloc] init];
        if (callbacks != NULL) {
            gHost.callbacks = *callbacks;
        }
        if (appNameUtf8 != NULL && appNameUtf8[0] != '\0') {
            gHost.appName = McStringFromUtf8(appNameUtf8);
        }
        if (cspHeaderUtf8 != NULL && cspHeaderUtf8[0] != '\0') {
            gHost.cspHeader = McStringFromUtf8(cspHeaderUtf8);
        }

        [NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];
        [NSApp setDelegate:gHost];
        [gHost buildMainMenu];

        if (appIconRgba != NULL && appIconWidth > 0 && appIconHeight > 0) {
            NSImage *appIcon = McCreateImageFromStraightRgba(
                appIconRgba, appIconWidth, appIconHeight,
                (double)appIconWidth, (double)appIconHeight, NO);
            if (appIcon != nil) {
                [NSApp setApplicationIconImage:appIcon];
            }
        }

        [gHost setupNotifications];
        return 1;
    }
}

__attribute__((visibility("default")))
void mc_mac_app_run(void) {
    @autoreleasepool {
        if (NSApp != nil) {
            [NSApp run];
        }
    }
}

__attribute__((visibility("default")))
void mc_mac_app_stop(void) {
    dispatch_async(dispatch_get_main_queue(), ^{
        @autoreleasepool {
            if (NSApp == nil) {
                return;
            }
            [NSApp stop:nil];
            NSEvent *wakeup = [NSEvent otherEventWithType:NSEventTypeApplicationDefined
                                                 location:NSZeroPoint
                                            modifierFlags:0
                                                timestamp:0
                                             windowNumber:0
                                                  context:nil
                                                  subtype:0
                                                    data1:0
                                                    data2:0];
            if (wakeup != nil) {
                [NSApp postEvent:wakeup atStart:YES];
            }
        }
    });
}

__attribute__((visibility("default")))
void mc_mac_update_main_menu_titles(
    const char *appName,
    const char *settingsTitle,
    const char *hideTitle,
    const char *quitTitle,
    const char *editTitle,
    const char *undoTitle,
    const char *redoTitle,
    const char *cutTitle,
    const char *copyTitle,
    const char *pasteTitle,
    const char *selectAllTitle,
    const char *windowTitle,
    const char *minimizeTitle,
    const char *closeTitle) {
    @autoreleasepool {
        if (gHost == nil) return;
        gHost.appName = McStringFromUtf8(appName);
        gHost.appMenuRootItem.title = gHost.appName;
        gHost.appMenuRootItem.submenu.title = gHost.appName;
        gHost.settingsMenuItem.title = McStringFromUtf8(settingsTitle);
        gHost.hideMenuItem.title = McStringFromUtf8(hideTitle);
        gHost.quitMenuItem.title = McStringFromUtf8(quitTitle);
        gHost.editMenuRootItem.title = McStringFromUtf8(editTitle);
        gHost.editMenuRootItem.submenu.title = McStringFromUtf8(editTitle);
        gHost.undoMenuItem.title = McStringFromUtf8(undoTitle);
        gHost.redoMenuItem.title = McStringFromUtf8(redoTitle);
        gHost.cutMenuItem.title = McStringFromUtf8(cutTitle);
        gHost.editCopyMenuItem.title = McStringFromUtf8(copyTitle);
        gHost.pasteMenuItem.title = McStringFromUtf8(pasteTitle);
        gHost.selectAllMenuItem.title = McStringFromUtf8(selectAllTitle);
        gHost.windowMenuRootItem.title = McStringFromUtf8(windowTitle);
        gHost.windowMenuRootItem.submenu.title = McStringFromUtf8(windowTitle);
        gHost.minimizeMenuItem.title = McStringFromUtf8(minimizeTitle);
        gHost.closeMenuItem.title = McStringFromUtf8(closeTitle);
    }
}

// ----------------------------------------------------------------------------
// Status Item (Menu Bar)
// ----------------------------------------------------------------------------

__attribute__((visibility("default")))
int32_t mc_mac_status_item_create(void) {
    @autoreleasepool {
        if (gHost == nil) return 0;
        if (gHost.statusItem != nil) return 1;

        NSStatusItem *item = [[NSStatusBar systemStatusBar] statusItemWithLength:NSSquareStatusItemLength];
        if (item == nil || item.button == nil) {
            return 0;
        }

        item.button.target = gHost;
        item.button.action = @selector(onStatusBarButtonClicked:);
        [item.button sendActionOn:(NSEventMaskLeftMouseUp | NSEventMaskRightMouseUp | NSEventMaskOtherMouseUp)];

        [item.button addObserver:gHost
                      forKeyPath:@"effectiveAppearance"
                         options:NSKeyValueObservingOptionNew
                         context:kStatusBarAppearanceContext];
        gHost.observingAppearance = YES;
        gHost.statusItem = item;

        // NSStatusBarButton often does not fire its action on middle-click (otherMouseUp).
        // Monitor local otherMouseUp events targeting the status item window to support middle-click.
        __weak McMacHostController *weakHost = gHost;
        gHost.middleClickMonitor = [NSEvent addLocalMonitorForEventsMatchingMask:NSEventMaskOtherMouseUp
                                                                         handler:^NSEvent * _Nullable(NSEvent *event) {
            McMacHostController *strongHost = weakHost;
            if (strongHost != nil &&
                strongHost.statusItem != nil &&
                strongHost.statusItem.button != nil &&
                event.buttonNumber == 2 &&
                event.window == strongHost.statusItem.button.window) {
                if (strongHost.callbacks.on_status_click != NULL) {
                    strongHost.callbacks.on_status_click(2);
                }
                return nil;
            }
            return event;
        }];

        return 1;
    }
}

__attribute__((visibility("default")))
int32_t mc_mac_status_item_is_dark_appearance(void) {
    @autoreleasepool {
        if (gHost == nil) return 1;
        return [gHost isDarkStatusBarAppearance] ? 1 : 0;
    }
}

__attribute__((visibility("default")))
void mc_mac_status_item_set_icon(
    const uint8_t *rgba,
    int32_t width,
    int32_t height,
    double pointSize,
    int32_t isTemplate) {
    @autoreleasepool {
        if (gHost == nil || gHost.statusItem == nil || gHost.statusItem.button == nil) {
            return;
        }
        NSImage *img = McCreateImageFromStraightRgba(
            rgba, width, height, pointSize, pointSize, isTemplate != 0);
        if (img != nil) {
            gHost.statusItem.button.image = img;
            gHost.statusItem.button.imageScaling = NSImageScaleProportionallyDown;
        }
    }
}

__attribute__((visibility("default")))
void mc_mac_status_item_set_tooltip(const char *tooltipUtf8) {
    @autoreleasepool {
        if (gHost == nil || gHost.statusItem == nil || gHost.statusItem.button == nil) {
            return;
        }
        gHost.statusItem.button.toolTip = McStringFromUtf8(tooltipUtf8);
    }
}

__attribute__((visibility("default")))
void mc_mac_status_item_popup_menu(
    const McMacMenuItem *items,
    int32_t count,
    double fontSizePt) {
    @autoreleasepool {
        if (gHost == nil || gHost.statusItem == nil || gHost.statusItem.button == nil ||
            items == NULL || count <= 0) {
            return;
        }

        CGFloat effectiveFontSize = fontSizePt > 6.0 ? (CGFloat)fontSizePt : 13.0;
        NSFont *regularFont = [NSFont menuFontOfSize:effectiveFontSize];
        NSFont *boldFont = [NSFont boldSystemFontOfSize:effectiveFontSize];
        NSFont *badgeFont = [NSFont monospacedDigitSystemFontOfSize:MAX(10.0, effectiveFontSize - 1.0)
                                                             weight:NSFontWeightMedium];

        NSMenu *rootMenu = [[NSMenu alloc] initWithTitle:@""];
        rootMenu.autoenablesItems = NO;
        rootMenu.font = regularFont;
        rootMenu.delegate = gHost;

        NSMutableDictionary<NSNumber *, NSMenu *> *menusById = [NSMutableDictionary dictionary];
        menusById[@(0)] = rootMenu;

        for (int32_t i = 0; i < count; i++) {
            const McMacMenuItem *entry = &items[i];
            NSMenu *parentMenu = menusById[@(entry->parent_id)] ?: rootMenu;

            if (entry->is_separator != 0) {
                [parentMenu addItem:[NSMenuItem separatorItem]];
                continue;
            }

            NSString *label = McStringFromUtf8(entry->label);
            NSString *badge = (entry->badge != NULL && entry->badge[0] != '\0')
                ? McStringFromUtf8(entry->badge)
                : nil;

            NSMenuItem *menuItem = [[NSMenuItem alloc] initWithTitle:label
                                                              action:nil
                                                       keyEquivalent:@""];
            menuItem.tag = entry->item_id;
            menuItem.enabled = (entry->enabled != 0);
            menuItem.state = (entry->checked != 0) ? NSControlStateValueOn : NSControlStateValueOff;

            if (entry->bold != 0 || badge != nil || effectiveFontSize != 13.0) {
                NSMutableAttributedString *attr = [[NSMutableAttributedString alloc]
                    initWithString:label
                        attributes:@{
                            NSFontAttributeName: (entry->bold != 0) ? boldFont : regularFont
                        }];

                if (badge != nil) {
                    NSColor *badgeColor = (entry->is_error != 0)
                        ? [NSColor systemRedColor]
                        : [NSColor secondaryLabelColor];
                    NSAttributedString *badgeStr = [[NSAttributedString alloc]
                        initWithString:[NSString stringWithFormat:@"  (%@)", badge]
                            attributes:@{
                                NSFontAttributeName: badgeFont,
                                NSForegroundColorAttributeName: badgeColor
                            }];
                    [attr appendAttributedString:badgeStr];
                }

                menuItem.attributedTitle = attr;
            }

            if (entry->icon_rgba != NULL && entry->icon_size > 0 && entry->icon_point_size > 0) {
                NSImage *icon = McCreateImageFromStraightRgba(
                    entry->icon_rgba,
                    entry->icon_size,
                    entry->icon_size,
                    entry->icon_point_size,
                    entry->icon_point_size,
                    NO);
                if (icon != nil) {
                    menuItem.image = icon;
                }
            }

            if (entry->has_submenu != 0) {
                NSMenu *sub = [[NSMenu alloc] initWithTitle:label];
                sub.autoenablesItems = NO;
                sub.font = regularFont;
                [menuItem setSubmenu:sub];
                menusById[@(entry->item_id)] = sub;
            } else if (entry->enabled != 0) {
                menuItem.target = gHost;
                menuItem.action = @selector(onMenuItemClicked:);
            }

            [parentMenu addItem:menuItem];
        }

        // Standard non-deprecated macOS 14/15 menu-bar presentation pattern:
        // temporarily attach menu, trigger performClick, and detach in menuDidClose:.
        gHost.statusItem.menu = rootMenu;
        [gHost.statusItem.button performClick:nil];
    }
}

__attribute__((visibility("default")))
void mc_mac_status_item_destroy(void) {
    @autoreleasepool {
        if (gHost == nil) return;

        if (gHost.middleClickMonitor != nil) {
            [NSEvent removeMonitor:gHost.middleClickMonitor];
            gHost.middleClickMonitor = nil;
        }

        if (gHost.statusItem != nil) {
            if (gHost.observingAppearance && gHost.statusItem.button != nil) {
                [gHost.statusItem.button removeObserver:gHost
                                             forKeyPath:@"effectiveAppearance"
                                                context:kStatusBarAppearanceContext];
                gHost.observingAppearance = NO;
            }
            gHost.statusItem.menu = nil;
            [[NSStatusBar systemStatusBar] removeStatusItem:gHost.statusItem];
            gHost.statusItem = nil;
        }
    }
}

// ----------------------------------------------------------------------------
// Main Settings Window & Embedded WKWebView
// ----------------------------------------------------------------------------

__attribute__((visibility("default")))
int32_t mc_mac_window_create(const char *titleUtf8, int32_t skinCode) {
    @autoreleasepool {
        if (gHost == nil) return 0;
        if (gHost.window != nil) return 1;

        NSRect frame = NSMakeRect(0, 0, 960, 766);
        NSWindowStyleMask style = NSWindowStyleMaskTitled |
                                  NSWindowStyleMaskClosable |
                                  NSWindowStyleMaskMiniaturizable |
                                  NSWindowStyleMaskResizable;

        NSWindow *window = [[NSWindow alloc] initWithContentRect:frame
                                                       styleMask:style
                                                         backing:NSBackingStoreBuffered
                                                           defer:NO];
        if (window == nil) {
            return 0;
        }

        window.title = McStringFromUtf8(titleUtf8);
        window.minSize = NSMakeSize(800, 540);
        window.releasedWhenClosed = NO;
        window.delegate = gHost;
        [window center];

        NSView *root = [[NSView alloc] initWithFrame:window.contentView.bounds];
        root.autoresizingMask = NSViewWidthSizable | NSViewHeightSizable;
        window.contentView = root;

        gHost.window = window;
        gHost.rootView = root;
        gHost.currentSkin = skinCode;

        NSColor *bg = McColorForSkin(skinCode);
        window.backgroundColor = bg;
        window.appearance = [NSAppearance appearanceNamed:(skinCode == 1 ? NSAppearanceNameAqua : NSAppearanceNameDarkAqua)];

        return 1;
    }
}

__attribute__((visibility("default")))
void mc_mac_window_set_title(const char *titleUtf8) {
    @autoreleasepool {
        if (gHost != nil && gHost.window != nil) {
            gHost.window.title = McStringFromUtf8(titleUtf8);
        }
    }
}

__attribute__((visibility("default")))
void mc_mac_window_apply_theme(int32_t skinCode) {
    @autoreleasepool {
        if (gHost == nil) return;
        gHost.currentSkin = skinCode;
        NSColor *bg = McColorForSkin(skinCode);
        if (gHost.window != nil) {
            gHost.window.backgroundColor = bg;
            gHost.window.appearance = [NSAppearance appearanceNamed:(skinCode == 1 ? NSAppearanceNameAqua : NSAppearanceNameDarkAqua)];
        }
        if (gHost.webView != nil) {
            gHost.webView.underPageBackgroundColor = bg;
        }
    }
}

__attribute__((visibility("default")))
void mc_mac_window_show(void) {
    @autoreleasepool {
        if (gHost == nil || gHost.window == nil) return;
        [NSApp setActivationPolicy:NSApplicationActivationPolicyRegular];
        [gHost.window makeKeyAndOrderFront:nil];
        [NSApp activate];
    }
}

__attribute__((visibility("default")))
void mc_mac_window_hide(void) {
    @autoreleasepool {
        if (gHost == nil || gHost.window == nil) return;
        [gHost.window orderOut:nil];
        [NSApp setActivationPolicy:NSApplicationActivationPolicyAccessory];
    }
}

__attribute__((visibility("default")))
void mc_mac_window_detach_webview(void) {
    @autoreleasepool {
        if (gHost == nil) return;
        [gHost.activeSchemeTasks removeAllObjects];

        if (gHost.userContentController != nil) {
            [gHost.userContentController removeScriptMessageHandlerForName:@"mailchecker"];
            gHost.userContentController = nil;
        }

        if (gHost.webView != nil) {
            gHost.webView.navigationDelegate = nil;
            gHost.webView.UIDelegate = nil;
            [gHost.webView stopLoading];
            [gHost.webView removeFromSuperview];
            gHost.webView = nil;
        }
    }
}

__attribute__((visibility("default")))
void mc_mac_window_clear_fallback(void) {
    @autoreleasepool {
        if (gHost != nil && gHost.fallbackView != nil) {
            [gHost.fallbackView removeFromSuperview];
            gHost.fallbackView = nil;
        }
    }
}

__attribute__((visibility("default")))
int32_t mc_mac_window_init_webview(const char *entryUrlUtf8) {
    @autoreleasepool {
        if (gHost == nil || gHost.window == nil || gHost.rootView == nil) {
            return 0;
        }

        mc_mac_window_clear_fallback();
        mc_mac_window_detach_webview();

        WKWebViewConfiguration *config = [[WKWebViewConfiguration alloc] init];
        config.websiteDataStore = [WKWebsiteDataStore nonPersistentDataStore];
        config.preferences.javaScriptCanOpenWindowsAutomatically = NO;
        config.preferences.elementFullscreenEnabled = NO;
        config.defaultWebpagePreferences.allowsContentJavaScript = YES;
        [config.preferences setValue:@NO forKey:@"developerExtrasEnabled"];

        WKUserContentController *ucc = [[WKUserContentController alloc] init];
        [ucc addScriptMessageHandler:gHost name:@"mailchecker"];
        config.userContentController = ucc;
        [config setURLSchemeHandler:gHost forURLScheme:@"mailchecker"];

        McMacWebView *webView = [[McMacWebView alloc] initWithFrame:gHost.rootView.bounds configuration:config];
        if (webView == nil) {
            [ucc removeScriptMessageHandlerForName:@"mailchecker"];
            return 0;
        }

        webView.autoresizingMask = NSViewWidthSizable | NSViewHeightSizable;
        webView.navigationDelegate = gHost;
        webView.UIDelegate = gHost;
        webView.allowsBackForwardNavigationGestures = NO;
        webView.allowsMagnification = NO;
        webView.allowsLinkPreview = NO;
        webView.underPageBackgroundColor = McColorForSkin(gHost.currentSkin);
        [webView setValue:@NO forKey:@"drawsBackground"];

        gHost.userContentController = ucc;
        gHost.webView = webView;
        [gHost.rootView addSubview:webView];

        NSURL *url = [NSURL URLWithString:McStringFromUtf8(entryUrlUtf8)];
        if (url != nil) {
            [webView loadRequest:[NSURLRequest requestWithURL:url]];
        }
        return 1;
    }
}

__attribute__((visibility("default")))
void mc_mac_window_reload_url(const char *entryUrlUtf8) {
    @autoreleasepool {
        if (gHost == nil || gHost.webView == nil) return;
        NSURL *url = [NSURL URLWithString:McStringFromUtf8(entryUrlUtf8)];
        if (url != nil) {
            [gHost.webView loadRequest:[NSURLRequest requestWithURL:url]];
        }
    }
}

__attribute__((visibility("default")))
void mc_mac_window_eval_js(const char *scriptUtf8) {
    @autoreleasepool {
        if (gHost == nil || gHost.webView == nil || scriptUtf8 == NULL) {
            return;
        }
        NSString *script = McStringFromUtf8(scriptUtf8);
        [gHost.webView evaluateJavaScript:script completionHandler:^(id _Nullable result, NSError * _Nullable error) {
            (void)result;
            (void)error;
        }];
    }
}

__attribute__((visibility("default")))
void mc_mac_window_show_fallback(
    const char *titleUtf8,
    const char *bodyUtf8,
    const char *retryLabelUtf8,
    const char *quitLabelUtf8) {
    @autoreleasepool {
        if (gHost == nil || gHost.rootView == nil) return;

        mc_mac_window_detach_webview();
        mc_mac_window_clear_fallback();

        NSView *container = [[NSView alloc] initWithFrame:gHost.rootView.bounds];
        container.autoresizingMask = NSViewWidthSizable | NSViewHeightSizable;

        NSStackView *stack = [[NSStackView alloc] initWithFrame:NSZeroRect];
        stack.orientation = NSUserInterfaceLayoutOrientationVertical;
        stack.alignment = NSLayoutAttributeLeading;
        stack.spacing = 14.0;
        stack.translatesAutoresizingMaskIntoConstraints = NO;

        NSTextField *titleLabel = [NSTextField wrappingLabelWithString:McStringFromUtf8(titleUtf8)];
        titleLabel.font = [NSFont systemFontOfSize:17.0 weight:NSFontWeightSemibold];
        titleLabel.textColor = [NSColor labelColor];

        NSTextField *bodyLabel = [NSTextField wrappingLabelWithString:McStringFromUtf8(bodyUtf8)];
        bodyLabel.font = [NSFont systemFontOfSize:13.0 weight:NSFontWeightRegular];
        bodyLabel.textColor = [NSColor secondaryLabelColor];

        NSStackView *buttons = [[NSStackView alloc] initWithFrame:NSZeroRect];
        buttons.orientation = NSUserInterfaceLayoutOrientationHorizontal;
        buttons.spacing = 10.0;

        NSButton *retryBtn = [NSButton buttonWithTitle:McStringFromUtf8(retryLabelUtf8)
                                                target:gHost
                                                action:@selector(onFallbackRetryClicked:)];
        retryBtn.bezelStyle = NSBezelStyleRounded;
        retryBtn.keyEquivalent = @"\r";

        NSButton *quitBtn = [NSButton buttonWithTitle:McStringFromUtf8(quitLabelUtf8)
                                               target:gHost
                                               action:@selector(onFallbackQuitClicked:)];
        quitBtn.bezelStyle = NSBezelStyleRounded;

        [buttons addArrangedSubview:retryBtn];
        [buttons addArrangedSubview:quitBtn];

        [stack addArrangedSubview:titleLabel];
        [stack addArrangedSubview:bodyLabel];
        [stack addArrangedSubview:buttons];
        [container addSubview:stack];

        [NSLayoutConstraint activateConstraints:@[
            [stack.centerXAnchor constraintEqualToAnchor:container.centerXAnchor],
            [stack.centerYAnchor constraintEqualToAnchor:container.centerYAnchor],
            [stack.widthAnchor constraintLessThanOrEqualToConstant:520.0],
            [stack.leadingAnchor constraintGreaterThanOrEqualToAnchor:container.leadingAnchor constant:40.0],
            [stack.trailingAnchor constraintLessThanOrEqualToAnchor:container.trailingAnchor constant:-40.0]
        ]];

        gHost.fallbackView = container;
        [gHost.rootView addSubview:container];
    }
}

__attribute__((visibility("default")))
void mc_mac_window_destroy(void) {
    @autoreleasepool {
        if (gHost == nil) return;
        mc_mac_window_clear_fallback();
        mc_mac_window_detach_webview();
        if (gHost.window != nil) {
            gHost.window.delegate = nil;
            [gHost.window orderOut:nil];
            [gHost.window close];
            gHost.window = nil;
            gHost.rootView = nil;
        }
    }
}

// ----------------------------------------------------------------------------
// Native Import / Export File Dialogs (NSOpenPanel / NSSavePanel)
// ----------------------------------------------------------------------------

__attribute__((visibility("default")))
void mc_mac_choose_backup_file(
    int32_t isExport,
    const char *titleUtf8,
    const char *defaultFileNameUtf8,
    McMacFileDialogCallback callback,
    void *ctx) {
    if (callback == NULL) {
        return;
    }

    NSString *title = McStringFromUtf8(titleUtf8);
    NSString *defaultName = McStringFromUtf8(defaultFileNameUtf8);

    dispatch_async(dispatch_get_main_queue(), ^{
        @autoreleasepool {
            NSSavePanel *panel = nil;
            if (isExport != 0) {
                NSSavePanel *savePanel = [NSSavePanel savePanel];
                savePanel.nameFieldStringValue = defaultName.length > 0 ? defaultName : @"MailChecker.json";
                savePanel.canCreateDirectories = YES;
                savePanel.extensionHidden = NO;
                panel = savePanel;
            } else {
                NSOpenPanel *openPanel = [NSOpenPanel openPanel];
                openPanel.allowsMultipleSelection = NO;
                openPanel.canChooseDirectories = NO;
                openPanel.canChooseFiles = YES;
                panel = openPanel;
            }

            panel.title = title;
            panel.allowedContentTypes = @[UTTypeJSON];

            void (^finish)(NSModalResponse) = ^(NSModalResponse response) {
                if (response == NSModalResponseOK && panel.URL != nil && panel.URL.isFileURL) {
                    const char *pathUtf8 = panel.URL.path.UTF8String;
                    callback(pathUtf8, ctx);
                } else {
                    callback(NULL, ctx);
                }
            };

            if (gHost != nil && gHost.window != nil && gHost.window.isVisible) {
                [panel beginSheetModalForWindow:gHost.window completionHandler:finish];
            } else {
                [panel beginWithCompletionHandler:finish];
            }
        }
    });
}

// ----------------------------------------------------------------------------
// macOS Keychain via Security.framework (no CLI process, no secrets in args/logs)
// ----------------------------------------------------------------------------

__attribute__((visibility("default")))
int32_t mc_mac_keychain_set(
    const char *serviceUtf8,
    const char *accountUtf8,
    const char *labelUtf8,
    const uint8_t *secretBytes,
    int32_t secretLen) {
    @autoreleasepool {
        if (serviceUtf8 == NULL || accountUtf8 == NULL || secretBytes == NULL || secretLen <= 0) {
            return errSecParam;
        }

        NSString *service = McStringFromUtf8(serviceUtf8);
        NSString *account = McStringFromUtf8(accountUtf8);
        NSString *label = (labelUtf8 != NULL && labelUtf8[0] != '\0')
            ? McStringFromUtf8(labelUtf8)
            : @"Mail Checker";
        NSData *secretData = [NSData dataWithBytes:secretBytes length:(NSUInteger)secretLen];

        NSDictionary *addQuery = @{
            (__bridge id)kSecClass: (__bridge id)kSecClassGenericPassword,
            (__bridge id)kSecAttrService: service,
            (__bridge id)kSecAttrAccount: account,
            (__bridge id)kSecAttrLabel: label,
            (__bridge id)kSecValueData: secretData
        };

        OSStatus status = SecItemAdd((__bridge CFDictionaryRef)addQuery, NULL);
        if (status == errSecDuplicateItem) {
            NSDictionary *matchQuery = @{
                (__bridge id)kSecClass: (__bridge id)kSecClassGenericPassword,
                (__bridge id)kSecAttrService: service,
                (__bridge id)kSecAttrAccount: account
            };
            NSDictionary *updateAttrs = @{
                (__bridge id)kSecAttrLabel: label,
                (__bridge id)kSecValueData: secretData
            };
            status = SecItemUpdate(
                (__bridge CFDictionaryRef)matchQuery,
                (__bridge CFDictionaryRef)updateAttrs);
        }

        return (int32_t)status;
    }
}

__attribute__((visibility("default")))
int32_t mc_mac_keychain_get(
    const char *serviceUtf8,
    const char *accountUtf8,
    uint8_t **outBytes,
    int32_t *outLen) {
    @autoreleasepool {
        if (outBytes != NULL) *outBytes = NULL;
        if (outLen != NULL) *outLen = 0;

        if (serviceUtf8 == NULL || accountUtf8 == NULL || outBytes == NULL || outLen == NULL) {
            return errSecParam;
        }

        NSDictionary *query = @{
            (__bridge id)kSecClass: (__bridge id)kSecClassGenericPassword,
            (__bridge id)kSecAttrService: McStringFromUtf8(serviceUtf8),
            (__bridge id)kSecAttrAccount: McStringFromUtf8(accountUtf8),
            (__bridge id)kSecReturnData: @YES,
            (__bridge id)kSecMatchLimit: (__bridge id)kSecMatchLimitOne
        };

        CFTypeRef result = NULL;
        OSStatus status = SecItemCopyMatching((__bridge CFDictionaryRef)query, &result);
        if (status != errSecSuccess) {
            if (result != NULL) {
                CFRelease(result);
            }
            return (int32_t)status;
        }

        NSData *data = CFBridgingRelease(result);
        if (![data isKindOfClass:[NSData class]] || data.length == 0) {
            return errSecItemNotFound;
        }

        uint8_t *copy = (uint8_t *)malloc(data.length);
        if (copy == NULL) {
            return errSecAllocate;
        }

        memcpy(copy, data.bytes, data.length);
        *outBytes = copy;
        *outLen = (int32_t)data.length;
        return errSecSuccess;
    }
}

__attribute__((visibility("default")))
int32_t mc_mac_keychain_has(
    const char *serviceUtf8,
    const char *accountUtf8,
    int32_t *outFound) {
    @autoreleasepool {
        if (outFound != NULL) *outFound = 0;
        if (serviceUtf8 == NULL || accountUtf8 == NULL || outFound == NULL) {
            return errSecParam;
        }

        // Request attributes only (not secret data) so probing existence avoids ACL prompts.
        NSDictionary *query = @{
            (__bridge id)kSecClass: (__bridge id)kSecClassGenericPassword,
            (__bridge id)kSecAttrService: McStringFromUtf8(serviceUtf8),
            (__bridge id)kSecAttrAccount: McStringFromUtf8(accountUtf8),
            (__bridge id)kSecReturnAttributes: @YES,
            (__bridge id)kSecMatchLimit: (__bridge id)kSecMatchLimitOne
        };

        CFTypeRef result = NULL;
        OSStatus status = SecItemCopyMatching((__bridge CFDictionaryRef)query, &result);
        if (result != NULL) {
            CFRelease(result);
        }

        if (status == errSecSuccess) {
            *outFound = 1;
            return errSecSuccess;
        }
        if (status == errSecItemNotFound) {
            *outFound = 0;
            return errSecSuccess;
        }
        return (int32_t)status;
    }
}

__attribute__((visibility("default")))
int32_t mc_mac_keychain_delete(const char *serviceUtf8, const char *accountUtf8) {
    @autoreleasepool {
        if (serviceUtf8 == NULL || accountUtf8 == NULL) {
            return errSecParam;
        }

        NSDictionary *query = @{
            (__bridge id)kSecClass: (__bridge id)kSecClassGenericPassword,
            (__bridge id)kSecAttrService: McStringFromUtf8(serviceUtf8),
            (__bridge id)kSecAttrAccount: McStringFromUtf8(accountUtf8)
        };

        OSStatus status = SecItemDelete((__bridge CFDictionaryRef)query);
        if (status == errSecItemNotFound) {
            return errSecSuccess;
        }
        return (int32_t)status;
    }
}

__attribute__((visibility("default")))
char *mc_mac_keychain_copy_error_message(int32_t status) {
    @autoreleasepool {
        CFStringRef msg = SecCopyErrorMessageString((OSStatus)status, NULL);
        if (msg == NULL) {
            return strdup("Unknown Keychain error");
        }
        NSString *nsMsg = CFBridgingRelease(msg);
        return McDupUtf8(nsMsg);
    }
}

// ----------------------------------------------------------------------------
// System Notifications (UNUserNotificationCenter)
// ----------------------------------------------------------------------------

__attribute__((visibility("default")))
int32_t mc_mac_notifications_available(void) {
    return (gHost != nil && gHost.notificationsAvailable) ? 1 : 0;
}

__attribute__((visibility("default")))
void mc_mac_notifications_request_auth(void) {
    @autoreleasepool {
        if (gHost == nil || !gHost.notificationsAvailable || gHost.notificationsAuthRequested) {
            return;
        }
        gHost.notificationsAuthRequested = YES;
        UNUserNotificationCenter *center = [UNUserNotificationCenter currentNotificationCenter];
        [center requestAuthorizationWithOptions:(UNAuthorizationOptionAlert | UNAuthorizationOptionBadge)
                              completionHandler:^(BOOL granted, NSError * _Nullable error) {
            (void)granted;
            (void)error;
        }];
    }
}

__attribute__((visibility("default")))
void mc_mac_notifications_show(
    const char *idUtf8,
    const char *titleUtf8,
    const char *bodyUtf8,
    const char *webmailUrlUtf8,
    McMacNotifyResultCallback callback,
    void *ctx) {
    @autoreleasepool {
        if (gHost == nil || !gHost.notificationsAvailable) {
            if (callback != NULL) {
                callback(0, "bundle_required", ctx);
            }
            return;
        }

        NSString *notifId = (idUtf8 != NULL && idUtf8[0] != '\0')
            ? McStringFromUtf8(idUtf8)
            : [[NSUUID UUID] UUIDString];
        NSString *title = McStringFromUtf8(titleUtf8);
        NSString *body = McStringFromUtf8(bodyUtf8);
        NSString *url = (webmailUrlUtf8 != NULL && webmailUrlUtf8[0] != '\0')
            ? McStringFromUtf8(webmailUrlUtf8)
            : nil;

        UNUserNotificationCenter *center = [UNUserNotificationCenter currentNotificationCenter];

        void (^deliver)(void) = ^{
            UNMutableNotificationContent *content = [[UNMutableNotificationContent alloc] init];
            content.title = title;
            content.body = body;
            if (url != nil) {
                content.userInfo = @{ @"webmailUrl": url };
            }

            UNNotificationRequest *request = [UNNotificationRequest requestWithIdentifier:notifId
                                                                                  content:content
                                                                                  trigger:nil];
            [center addNotificationRequest:request withCompletionHandler:^(NSError * _Nullable error) {
                if (callback == NULL) {
                    return;
                }
                if (error != nil) {
                    callback(0, error.localizedDescription.UTF8String ?: "notification_error", ctx);
                } else {
                    callback(1, NULL, ctx);
                }
            }];
        };

        [center getNotificationSettingsWithCompletionHandler:^(UNNotificationSettings * _Nonnull settings) {
            if (settings.authorizationStatus == UNAuthorizationStatusDenied) {
                if (callback != NULL) {
                    callback(0, "permission_denied", ctx);
                }
                return;
            }

            if (settings.authorizationStatus == UNAuthorizationStatusNotDetermined) {
                gHost.notificationsAuthRequested = YES;
                [center requestAuthorizationWithOptions:(UNAuthorizationOptionAlert | UNAuthorizationOptionBadge)
                                      completionHandler:^(BOOL granted, NSError * _Nullable error) {
                    if (!granted) {
                        if (callback != NULL) {
                            const char *reason = (error != nil && error.localizedDescription != nil)
                                ? error.localizedDescription.UTF8String
                                : "permission_denied";
                            callback(0, reason, ctx);
                        }
                        return;
                    }
                    deliver();
                }];
                return;
            }

            deliver();
        }];
    }
}

// ----------------------------------------------------------------------------
// Sound (NSSound / NSBeep) & Browser Launcher (NSWorkspace)
// ----------------------------------------------------------------------------

__attribute__((visibility("default")))
int32_t mc_mac_sound_play(const char *customSoundPathUtf8) {
    NSString *customPath = (customSoundPathUtf8 != NULL && customSoundPathUtf8[0] != '\0')
        ? McStringFromUtf8(customSoundPathUtf8)
        : nil;

    dispatch_async(dispatch_get_main_queue(), ^{
        @autoreleasepool {
            if (customPath != nil && [[NSFileManager defaultManager] fileExistsAtPath:customPath]) {
                NSSound *customSound = [[NSSound alloc] initWithContentsOfFile:customPath byReference:YES];
                if (customSound != nil && [customSound play]) {
                    return;
                }
            }

            NSArray<NSString *> *systemSounds = @[@"Glass", @"Ping", @"Pop", @"Purr", @"Tink"];
            for (NSString *name in systemSounds) {
                NSSound *sound = [NSSound soundNamed:name];
                if (sound != nil && [sound play]) {
                    return;
                }
            }

            NSBeep();
        }
    });
    return 1;
}

__attribute__((visibility("default")))
int32_t mc_mac_open_url(const char *urlUtf8) {
    @autoreleasepool {
        if (urlUtf8 == NULL || urlUtf8[0] == '\0') {
            return 0;
        }
        NSURL *url = [NSURL URLWithString:McStringFromUtf8(urlUtf8)];
        if (url == nil) {
            return 0;
        }
        return [[NSWorkspace sharedWorkspace] openURL:url] ? 1 : 0;
    }
}
