/**************************************************************************/
/*  Godot iOS plugin stub plus the private StS2 launcher Keychain bridge. */
/**************************************************************************/

#include <CoreFoundation/CoreFoundation.h>
#include <Security/Security.h>
#include <cstdint>
#include <cstring>

// Godot Plugins
void godot_apple_embedded_plugins_initialize();
void godot_apple_embedded_plugins_deinitialize();

void godot_apple_embedded_plugins_initialize() {
}

void godot_apple_embedded_plugins_deinitialize() {
}

namespace {

CFMutableDictionaryRef make_keychain_query() {
    CFMutableDictionaryRef query = CFDictionaryCreateMutable(
        kCFAllocatorDefault,
        0,
        &kCFTypeDictionaryKeyCallBacks,
        &kCFTypeDictionaryValueCallBacks
    );
    CFDictionarySetValue(query, kSecClass, kSecClassGenericPassword);
    CFDictionarySetValue(query, kSecAttrService, CFSTR("dev.sts2apple.game.steam"));
    CFDictionarySetValue(query, kSecAttrAccount, CFSTR("persistent-session"));
    return query;
}

} // namespace

extern "C" __attribute__((visibility("default"), used)) int32_t sts2_apple_keychain_set(
    const uint8_t *data,
    int32_t length
) {
    if (data == nullptr || length < 0) {
        return static_cast<int32_t>(errSecParam);
    }

    CFMutableDictionaryRef query = make_keychain_query();
    SecItemDelete(query);

    CFDataRef value = CFDataCreate(kCFAllocatorDefault, data, length);
    CFDictionarySetValue(query, kSecValueData, value);
    CFDictionarySetValue(
        query,
        kSecAttrAccessible,
        kSecAttrAccessibleAfterFirstUnlockThisDeviceOnly
    );
    OSStatus status = SecItemAdd(query, nullptr);
    CFRelease(value);
    CFRelease(query);
    return static_cast<int32_t>(status);
}

extern "C" __attribute__((visibility("default"), used)) int32_t sts2_apple_keychain_get(
    uint8_t *output,
    int32_t capacity
) {
    CFMutableDictionaryRef query = make_keychain_query();
    CFDictionarySetValue(query, kSecReturnData, kCFBooleanTrue);
    CFDictionarySetValue(query, kSecMatchLimit, kSecMatchLimitOne);

    CFTypeRef result = nullptr;
    OSStatus status = SecItemCopyMatching(query, &result);
    CFRelease(query);
    if (status != errSecSuccess) {
        return static_cast<int32_t>(status);
    }

    CFDataRef value = static_cast<CFDataRef>(result);
    CFIndex length = CFDataGetLength(value);
    if (length > INT32_MAX) {
        CFRelease(value);
        return static_cast<int32_t>(errSecDecode);
    }
    if (output == nullptr || capacity == 0) {
        CFRelease(value);
        return static_cast<int32_t>(length);
    }
    if (capacity < length) {
        CFRelease(value);
        return static_cast<int32_t>(errSecBufferTooSmall);
    }

    std::memcpy(output, CFDataGetBytePtr(value), static_cast<size_t>(length));
    CFRelease(value);
    return static_cast<int32_t>(length);
}

extern "C" __attribute__((visibility("default"), used)) int32_t sts2_apple_keychain_delete() {
    CFMutableDictionaryRef query = make_keychain_query();
    OSStatus status = SecItemDelete(query);
    CFRelease(query);
    return static_cast<int32_t>(status);
}
