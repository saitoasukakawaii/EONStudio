#pragma once
#include <stddef.h>
#if defined(_WIN32) && defined(EON_BUILD)
#define EON_API __declspec(dllexport)
#elif defined(_WIN32)
#define EON_API __declspec(dllimport)
#else
#define EON_API
#endif
#ifdef __cplusplus
extern "C" {
#endif
/* UTF-8 bytes with explicit size. Returns NULL on success, otherwise a
   thread-local message valid until the next call on this thread.
   Drafts may contain unused ports. The upstream compiler owns physics checks. */
EON_API const char* eon_validate_v2(const char* data, size_t size,
                                    const char* catalog, int require_connected);
#ifdef __cplusplus
}
#endif
