//! A small C interface to livesplit-hotkey. The hotkeys of livesplit-core's own
//! C API drive livesplit-core's timer, whereas the port runs LiveSplit's.

use livesplit_hotkey::{ConsumePreference, Hook, Hotkey};
use std::ffi::{CStr, c_char};

/// Called on the hook's own thread with the id of the pressed hotkey.
type Callback = extern "C" fn(u32);

pub struct Bridge {
    hook: Hook,
    callback: Callback,
}

#[cfg(target_os = "macos")]
#[link(name = "ApplicationServices", kind = "framework")]
unsafe extern "C" {
    fn AXIsProcessTrusted() -> u8;
}

fn create() -> Result<Hook, String> {
    // Without a preference, the keys also reach the focused application where
    // the system allows it.
    let hook = Hook::with_consume_preference(ConsumePreference::NoPreference);

    // Creating the hook asks macOS for the permission. An event tap may get
    // created without it and then stay silent, so check for it explicitly.
    #[cfg(target_os = "macos")]
    if unsafe { AXIsProcessTrusted() } == 0 {
        return Err("permission".into());
    }

    hook.map_err(|e| e.to_string())
}

/// Copies the message into the buffer, truncated and nul terminated.
unsafe fn report(message: &str, buffer: *mut u8, length: usize) {
    if length > 0 {
        let count = message.len().min(length - 1);
        unsafe {
            buffer.copy_from_nonoverlapping(message.as_ptr(), count);
            *buffer.add(count) = 0;
        }
    }
}

/// Returns null and describes the problem in `error` if there can be no hook.
///
/// # Safety
/// `error` must point to `length` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn livesplit_hotkeys_new(
    callback: Callback,
    error: *mut u8,
    length: usize,
) -> *mut Bridge {
    match create() {
        Ok(hook) => Box::into_raw(Box::new(Bridge { hook, callback })),
        Err(message) => {
            unsafe { report(&message, error, length) };
            std::ptr::null_mut()
        }
    }
}

/// Registers a hotkey such as `Numpad1` or `Ctrl + KeyS`.
///
/// # Safety
/// `bridge` must come from `livesplit_hotkeys_new`, `hotkey` must be a nul
/// terminated string and `error` must point to `length` writable bytes.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn livesplit_hotkeys_register(
    bridge: *const Bridge,
    hotkey: *const c_char,
    id: u32,
    error: *mut u8,
    length: usize,
) -> bool {
    let bridge = unsafe { &*bridge };
    let result = unsafe { CStr::from_ptr(hotkey) }
        .to_str()
        .ok()
        .and_then(|text| text.parse::<Hotkey>().ok())
        .ok_or_else(|| "Unknown hotkey.".to_string())
        .and_then(|hotkey| {
            let callback = bridge.callback;
            bridge
                .hook
                .register(hotkey, move || callback(id))
                .map_err(|e| e.to_string())
        });

    match result {
        Ok(()) => true,
        Err(message) => {
            unsafe { report(&message, error, length) };
            false
        }
    }
}

/// Releases the hook along with its hotkeys.
///
/// # Safety
/// `bridge` must come from `livesplit_hotkeys_new` and not be used afterwards.
#[unsafe(no_mangle)]
pub unsafe extern "C" fn livesplit_hotkeys_free(bridge: *mut Bridge) {
    drop(unsafe { Box::from_raw(bridge) });
}
