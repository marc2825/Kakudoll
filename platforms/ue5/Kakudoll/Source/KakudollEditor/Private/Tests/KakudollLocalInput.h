#pragma once

#include "CoreMinimal.h"

#if WITH_DEV_AUTOMATION_TESTS
class FAutomationTestBase;
class USkeletalMesh;
class UKakudollProfile;

namespace KakudollLocalInput
{
    bool SaveNewAsset(UObject* Asset);
    bool Verify(FAutomationTestBase& Test);
    bool VerifyPose(USkeletalMesh* Source, USkeletalMesh* Copy, UKakudollProfile* Profile,
        FName Expression, FName Bone, FAutomationTestBase& Test);
}
#endif
