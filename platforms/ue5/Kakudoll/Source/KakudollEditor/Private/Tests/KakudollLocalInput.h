#pragma once

#include "CoreMinimal.h"

#if WITH_DEV_AUTOMATION_TESTS
class FAutomationTestBase;

namespace KakudollLocalInput
{
    bool SaveNewAsset(UObject* Asset);
    bool Verify(FAutomationTestBase& Test);
}
#endif
