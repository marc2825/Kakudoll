#pragma once

#include "CoreMinimal.h"
#include "Factories/Factory.h"
#include "KakudollProfileFactory.generated.h"

/** Unity 用文書から変換した .kdu を Content Browser で読み込みます。 */
UCLASS()
class UKakudollProfileFactory : public UFactory
{
    GENERATED_BODY()
public:
    UKakudollProfileFactory();

    virtual bool FactoryCanImport(const FString& Filename) override;
    virtual UObject* FactoryCreateFile(UClass* InClass, UObject* InParent, FName InName, EObjectFlags Flags,
        const FString& Filename, const TCHAR* Parms, FFeedbackContext* Warn, bool& bOutOperationCanceled) override;
};
