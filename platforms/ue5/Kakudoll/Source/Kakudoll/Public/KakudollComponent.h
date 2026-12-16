#pragma once

#include "CoreMinimal.h"
#include "Components/ActorComponent.h"
#include "KakudollProfile.h"
#include "KakudollComponent.generated.h"

class USkeletalMeshComponent;
class UCameraComponent;
class USceneCaptureComponent2D;

/** 1 台のカメラに対する視点依存の補正を、専用の Morph Target に適用します。 */
UCLASS(ClassGroup=(Animation), meta=(BlueprintSpawnableComponent))
class KAKUDOLL_API UKakudollComponent : public UActorComponent
{
    GENERATED_BODY()

public:
    UKakudollComponent();

    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    TObjectPtr<UKakudollProfile> Profile;

    /** 未指定の場合は同じ Actor の最初の Skeletal Mesh を使います。 */
    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    TObjectPtr<USkeletalMeshComponent> TargetMesh;

    /** 正面が +X、右が +Y、上が +Z になるように用意したボーンまたはソケット。 */
    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    FName HeadSocket = TEXT("head");

    /** カメラと Scene Capture が両方未指定の場合は、ローカル プレイヤー 0 のカメラを使います。 */
    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    TObjectPtr<UCameraComponent> ViewCamera;

    /** View Camera が未指定のときに、この撮影用カメラの位置を使います。 */
    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    TObjectPtr<USceneCaptureComponent2D> ViewCapture;

    /** Leader Pose でボーンを共有する撮影用メッシュでも、視点の補正だけは独立に評価します。 */
    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    bool bIndependentFollowerView = false;

    /** 手動更新するときは無効にし、Apply Camera Position を呼びます。 */
    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    bool bFollowCamera = true;

    /** ワールドのカメラ位置からボーンを参照して補正します。失敗時は補正を解除します。 */
    UFUNCTION(BlueprintCallable, Category="Kakudoll")
    bool ApplyCameraPosition(FVector CameraWorld);

    /** 角度を直接指定し、検証済みの専用 Morph Target にだけ適用します。 */
    UFUNCTION(BlueprintCallable, Category="Kakudoll")
    bool ApplyAngles(double Yaw, double Pitch);

    /** 最後に自分が書いた値だけを、上書き前の状態に戻します。 */
    UFUNCTION(BlueprintCallable, Category="Kakudoll")
    void ReleaseMorphs();

    /** 選択中のメッシュと LOD に対し、プロジェクト設定が Compute Skin Cache を許可しているか返します。 */
    UFUNCTION(BlueprintPure, Category="Kakudoll")
    bool IsSkinCacheAllowed() const;

    /** 現在の描画設定で GPU モーフを使えるかを調べます。個々のアセットや GPU 容量は検査しません。 */
    UFUNCTION(BlueprintPure, Category="Kakudoll", meta=(DisplayName="Is GPU Morph Rendering Configured"))
    bool IsGpuMorphRenderingConfigured() const;

    /** ゲーム中の対象コンポーネントで、無効な LOD だけ Skin Cache を許可します。失敗時には設定を戻します。 */
    UFUNCTION(BlueprintCallable, Category="Kakudoll")
    bool TryEnableSkinCacheForTarget();

    virtual void TickComponent(float DeltaTime, ELevelTick TickType, FActorComponentTickFunction* TickFunction) override;
    virtual void Deactivate() override;
    virtual void EndPlay(const EEndPlayReason::Type Reason) override;
    virtual void OnUnregister() override;

private:
    struct FOwnedMorph
    {
        FName Name;
        float Previous = 0;
        float Last = 0;
        bool bHadValue = false;
    };

    TWeakObjectPtr<USkeletalMeshComponent> Driven;
    FOwnedMorph Slots[FKakudollGrid::MaxKeys];
    // このコンポーネントで変えた値だけをまとめ、フレーム間で領域を再利用する。
    TMap<FName, float> PendingWeights;
    TWeakObjectPtr<USkeletalMeshComponent> WarnedMesh;

    USkeletalMeshComponent* ResolveTarget() const;
    bool ApplyTo(USkeletalMeshComponent* Mesh, double Yaw, double Pitch);
    void ReleaseSlot(FOwnedMorph& Slot);
    void UpdateVisibleWeights();
};
