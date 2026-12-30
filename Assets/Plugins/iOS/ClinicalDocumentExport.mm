#import <Foundation/Foundation.h>
#import <UIKit/UIKit.h>
#import "UnityInterface.h"
#include <atomic>

// The registration and the raw CSVs never go in Documents or the picker.
extern "C" const char *PTClinicalRoot(void)
{
    static NSString *rootPath;
    if (rootPath) return rootPath.UTF8String;
    NSFileManager *files = NSFileManager.defaultManager;
    NSURL *support = [files URLForDirectory:NSApplicationSupportDirectory
                                  inDomain:NSUserDomainMask appropriateForURL:nil
                                    create:YES error:nil];
    NSURL *root = [support URLByAppendingPathComponent:@"PulmoTrainer" isDirectory:YES];
    if (!root || ![files createDirectoryAtURL:root withIntermediateDirectories:YES
                                     attributes:nil error:nil] ||
        ![root setResourceValue:@YES forKey:NSURLIsExcludedFromBackupKey error:nil]) return nullptr;
    rootPath = [root.path copy];
    return rootPath.UTF8String;
}

enum { PTFailed = -1, PTPending = 0, PTSuccess = 1, PTCancelled = 2 };
static std::atomic<int> exportResult(PTFailed);

@interface PTClinicalExportDelegate : NSObject <UIDocumentPickerDelegate, UIAdaptivePresentationControllerDelegate>
@end

@implementation PTClinicalExportDelegate
- (void)documentPicker:(UIDocumentPickerViewController *)controller
    didPickDocumentsAtURLs:(NSArray<NSURL *> *)urls
{
    exportResult.store(urls.count ? PTSuccess : PTFailed);
}

- (void)documentPickerWasCancelled:(UIDocumentPickerViewController *)controller
{
    exportResult.store(PTCancelled);
}

- (void)presentationControllerDidDismiss:(UIPresentationController *)controller
{
    int pending = PTPending;
    exportResult.compare_exchange_strong(pending, PTCancelled);
}
@end

extern "C" void PTBeginClinicalExport(const char *zipPath)
{
    if (exportResult.exchange(PTPending) == PTPending) return;
    NSString *path = [NSString stringWithUTF8String:zipPath];
    dispatch_async(dispatch_get_main_queue(), ^{
        UIViewController *host = UnityGetGLViewController();
        if (!host.view.window || host.presentedViewController ||
            ![NSFileManager.defaultManager fileExistsAtPath:path]) {
            exportResult.store(PTFailed);
            return;
        }
        static PTClinicalExportDelegate *delegate = [PTClinicalExportDelegate new];
        NSURL *archive = [NSURL fileURLWithPath:path];
        UIDocumentPickerViewController *picker = [[UIDocumentPickerViewController alloc]
            initForExportingURLs:@[archive] asCopy:YES];
        picker.delegate = delegate;
        picker.modalPresentationStyle = UIModalPresentationFormSheet;
        picker.presentationController.delegate = delegate;
        [host presentViewController:picker animated:YES completion:nil];
#if !__has_feature(objc_arc)
        [picker release];
#endif
    });
}

extern "C" int PTPollClinicalExport(void) { return exportResult.load(); }
