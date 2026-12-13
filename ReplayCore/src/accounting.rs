// Count cumulative requested heap bytes for the synchronous native call, including reallocations.
use std::{
    alloc::{GlobalAlloc, Layout, System},
    cell::Cell,
};
thread_local! { static BYTES:Cell<u64>=const {Cell::new(0)}; }
pub fn reset() {
    BYTES.set(0);
}
pub fn total() -> u64 {
    BYTES.get()
}
struct Meter;
#[global_allocator]
static HEAP: Meter = Meter;
unsafe impl GlobalAlloc for Meter {
    unsafe fn alloc(&self, layout: Layout) -> *mut u8 {
        BYTES.set(BYTES.get() + layout.size() as u64);
        System.alloc(layout)
    }
    unsafe fn dealloc(&self, p: *mut u8, layout: Layout) {
        System.dealloc(p, layout);
    }
    unsafe fn alloc_zeroed(&self, layout: Layout) -> *mut u8 {
        BYTES.set(BYTES.get() + layout.size() as u64);
        System.alloc_zeroed(layout)
    }
    unsafe fn realloc(&self, p: *mut u8, layout: Layout, size: usize) -> *mut u8 {
        BYTES.set(BYTES.get() + size as u64);
        System.realloc(p, layout, size)
    }
}
