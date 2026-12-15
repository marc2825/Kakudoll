#include "KakudollProfile.h"

namespace
{
bool Ordered(const TArray<double>& Keys, double Start, double End)
{
    if (!FMath::IsFinite(Start) || !FMath::IsFinite(End) || Start >= End) return false;
    double Last = Start;
    for (const double Angle : Keys)
    {
        if (!FMath::IsFinite(Angle) || Angle <= Last || Angle >= End) return false;
        Last = Angle;
    }
    return true;
}

double Smooth(double T)
{
    return T * T * (3.0 - 2.0 * T);
}

void Axis(const TArray<double>& Keys, double Start, double End, double Angle, bool bLinear, double* Out)
{
    if (Angle <= Start || Angle >= End) return;
    if (Angle <= Keys[0])
    {
        Out[0] = Smooth((Angle - Start) / (Keys[0] - Start));
        return;
    }
    for (int32 I = 1; I < Keys.Num(); ++I)
    {
        if (Angle > Keys[I]) continue;
        const double U = (Angle - Keys[I - 1]) / (Keys[I] - Keys[I - 1]);
        const double T = bLinear ? U : Smooth(U);
        Out[I - 1] = 1.0 - T;
        Out[I] = T;
        return;
    }
    Out[Keys.Num() - 1] = 1.0 - Smooth((Angle - Keys.Last()) / (End - Keys.Last()));
}
}

bool FKakudollGrid::IsValid() const
{
    if (Yaws.Num() < 1 || Yaws.Num() > MaxKeys || Pitches.Num() > 4 || MorphNames.Num() > MaxKeys ||
        MorphNames.Num() != Yaws.Num() * FMath::Max(1, Pitches.Num()) || YawStart < -180.0 ||
        YawStart >= 180.0 || YawEnd - YawStart >= 360.0 || !Ordered(Yaws, YawStart, YawEnd)) return false;
    if (!Pitches.IsEmpty() && (PitchStart < -90 || PitchEnd > 90 || !Ordered(Pitches, PitchStart, PitchEnd))) return false;

    bool bAny = false;
    for (int32 I = 0; I < MorphNames.Num(); ++I)
    {
        if (MorphNames[I].IsNone()) continue;
        bAny = true;
        for (int32 J = 0; J < I; ++J)
            if (MorphNames[I] == MorphNames[J]) return false;
    }
    return bAny;
}

bool FKakudollGrid::Evaluate(double Yaw, double Pitch, double (&Weights)[MaxKeys]) const
{
    FMemory::Memzero(Weights, sizeof(Weights));
    if (!IsValid() || !FMath::IsFinite(Yaw) || (!Pitches.IsEmpty() && !FMath::IsFinite(Pitch))) return false;
    double Offset = FMath::Fmod(FMath::Fmod(Yaw, 360.0) - YawStart, 360.0);
    if (Offset < 0.0) Offset += 360.0;
    double Horizontal[MaxKeys] = {};
    double Vertical[4] = {};
    Axis(Yaws, YawStart, YawEnd, YawStart + Offset, bLinear, Horizontal);
    if (Pitches.IsEmpty()) Vertical[0] = 1.0;
    else Axis(Pitches, PitchStart, PitchEnd, Pitch, bLinear, Vertical);
    for (int32 I = 0; I < MorphNames.Num(); ++I)
        Weights[I] = Horizontal[I % Yaws.Num()] * Vertical[I / Yaws.Num()];
    return true;
}

bool UKakudollProfile::GetViewAngles(const FTransform& HeadWorld, FVector CameraWorld, double& Yaw, double& Pitch) const
{
    Yaw = Pitch = 0;
    if (!HeadWorld.IsValid() || HeadWorld.GetScale3D().GetAbsMin() < UE_SMALL_NUMBER || CameraWorld.ContainsNaN() ||
        ViewOrigin.ContainsNaN() || ViewRotation.ContainsNaN() || !ViewRotation.IsNormalized()) return false;
    const FVector Local = HeadWorld.InverseTransformPosition(CameraWorld) - ViewOrigin;
    const FVector Direction = ViewRotation.GetNormalized().RotateVector(Local);
    const double Length2 = Direction.SizeSquared();
    if (!FMath::IsFinite(Length2) || Length2 <= 1e-20) return false;
    Yaw = FMath::RadiansToDegrees(FMath::Atan2(Direction.Y, Direction.X));
    if (Yaw <= -180.0) Yaw += 360.0;
    Pitch = FMath::RadiansToDegrees(FMath::Asin(FMath::Clamp(Direction.Z / FMath::Sqrt(Length2), -1.0, 1.0)));
    return true;
}

bool UKakudollProfile::EvaluateAngles(double Yaw, double Pitch, TArray<float>& Weights) const
{
    double Values[FKakudollGrid::MaxKeys];
    Weights.Reset();
    if (!Grid.Evaluate(Yaw, Pitch, Values)) return false;
    for (int32 I = 0; I < Grid.MorphNames.Num(); ++I) Weights.Add(static_cast<float>(Values[I]));
    return true;
}
