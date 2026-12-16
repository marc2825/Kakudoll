#pragma once

#include "CoreMinimal.h"
#include "Engine/GameInstance.h"
#include "KakudollCheckGameInstance.generated.h"

/** 隔離したゲームでのみ、保存した補正を実際の描画から照合します。 */
UCLASS()
class UKakudollCheckGameInstance : public UGameInstance
{
    GENERATED_BODY()

    virtual void OnStart() override;
    virtual void Shutdown() override;
    void Inspect(UWorld* World, ELevelTick TickType, float DeltaSeconds);
    void InspectLocal();
    void Finish(bool bSuccess, const TCHAR* Detail);
    bool Measure(class USceneCaptureComponent2D* Probe, double& Center);

    UPROPERTY()
    TObjectPtr<class USkeletalMeshComponent> Mesh;
    UPROPERTY()
    TObjectPtr<class UKakudollComponent> Driver;
    UPROPERTY()
    TObjectPtr<class USceneCaptureComponent2D> Capture;
    UPROPERTY()
    TObjectPtr<class USkeletalMeshComponent> Follower;
    UPROPERTY()
    TObjectPtr<class UKakudollComponent> Secondary;
    UPROPERTY()
    TObjectPtr<class USceneCaptureComponent2D> SecondCapture;

    FDelegateHandle AfterTick;
    FName Morph;
    int32 Index = INDEX_NONE;
    double WaitingSince = 0;
    int32 Frame = -4;
    int32 Cycles = 1;
    int32 LocalKey = INDEX_NONE;
    FName LocalExpression;
    int32 LocalExpressionIndex = INDEX_NONE;
    TArray<float> NeutralDepth;
    TArray<float> ActiveDepth;
    double Baseline[3] = {};
    double SecondBaseline[3] = {};
    bool bMatched = true;
};
