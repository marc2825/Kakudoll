#pragma once

#include "CoreMinimal.h"

#if WITH_DEV_AUTOMATION_TESTS
class FAutomationTestBase;

namespace KakudollLocalInput
{
    bool Verify(FAutomationTestBase& Test);
}
#endif
