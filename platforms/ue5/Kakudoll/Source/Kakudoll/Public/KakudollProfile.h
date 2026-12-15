#pragma once

#include "CoreMinimal.h"
#include "Engine/DataAsset.h"
#include "KakudollProfile.generated.h"

/** 角度の範囲とキー。空の Morph 名は明示的な中立キーを表します。 */
USTRUCT(BlueprintType)
struct KAKUDOLL_API FKakudollGrid
{
    GENERATED_BODY()

    static constexpr int32 MaxKeys = 16;

    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    double YawStart = -120.0;

    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    double YawEnd = 120.0;

    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    TArray<double> Yaws;

    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    double PitchStart = -90.0;

    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    double PitchEnd = 90.0;

    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    TArray<double> Pitches;

    /** キー間だけを直線にします。支持端への遷移は常に smoothstep です。 */
    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    bool bLinear = false;

    /** Pitch の段ごとに Yaw の列を並べます。 */
    UPROPERTY(EditAnywhere, BlueprintReadWrite, Category="Kakudoll")
    TArray<FName> MorphNames;

    /** 支持区間、格子、名前の重複を検証します。 */
    bool IsValid() const;

    /** 全キーの重みを上書きします。入力が不正ならゼロに戻して失敗します。 */
    bool Evaluate(double Yaw, double Pitch, double (&Weights)[MaxKeys]) const;
};

/** 頭部ローカルの視点と Skeletal Mesh の Morph Target を結び付けるデータです。 */
UCLASS(BlueprintType)
class KAKUDOLL_API UKakudollProfile : public UDataAsset
{
    GENERATED_BODY()

public:
    UPROPERTY(EditAnywhere, BlueprintReadOnly, Category="Kakudoll")
    FKakudollGrid Grid;

    /** 頭部ローカルから差し引く原点（UE の cm）。 */
    UPROPERTY(EditAnywhere, BlueprintReadOnly, Category="Kakudoll")
    FVector ViewOrigin = FVector::ZeroVector;

    /** 原点を引いた後、視点の枠に移す回転です。 */
    UPROPERTY(EditAnywhere, BlueprintReadOnly, Category="Kakudoll")
    FQuat ViewRotation = FQuat::Identity;

    /** 頭部の正面を +X、右を +Y、上を +Z として視点角度を求めます。 */
    UFUNCTION(BlueprintPure, Category="Kakudoll")
    bool GetViewAngles(const FTransform& HeadWorld, FVector CameraWorld, double& Yaw, double& Pitch) const;

    /** Blueprint から格子を確認するための関数です。毎フレームの再生はコンポーネントが行います。 */
    UFUNCTION(BlueprintCallable, Category="Kakudoll")
    bool EvaluateAngles(double Yaw, double Pitch, TArray<float>& Weights) const;

#if WITH_EDITORONLY_DATA
    /** インポート元のマテリアルスロット名で対象の面を限定します。空欄は全体です。 */
    UPROPERTY(EditAnywhere, Category="Kakudoll|Mesh")
    TArray<FName> ImportedMaterialSlots;

    /** LOD 0 で .kdu から UE への軸の入れ替えと符号を判定します。候補が複数あれば中止します。 */
    UPROPERTY(EditAnywhere, Category="Kakudoll|Mesh")
    bool bDetectMeshAxes = false;

    /** 対象の範囲から LOD 0 の一様な倍率と原点を推定し、全基準頂点の一致を確認します。 */
    UPROPERTY(EditAnywhere, Category="Kakudoll|Mesh")
    bool bFitMeshScaleAndOffset = false;

    /** 顔と体が結合された場合などに限り、基準データにない UE 頂点をそのまま残します。 */
    UPROPERTY(EditAnywhere, Category="Kakudoll|Mesh")
    bool bAllowExtraVertices = false;

    /** エディターで再度複製を作るための入力。パッケージ化したゲームには含めません。 */
    UPROPERTY()
    TArray<uint8> TransferData;
#endif
};
