# Сборка Кадра

Все команды выполняются из корня репозитория. Установите .NET SDK 10. Для разработки на компьютере откройте `Kadr.slnx` в Visual Studio или папку репозитория в VS Code. Решение `Kadr.All.slnx` дополнительно включает Android и iOS.

## Windows, Linux и macOS

```sh
dotnet build Kadr.slnx -c Release
dotnet test Kadr.slnx -c Release
dotnet run --project src/Kadr.Desktop
```

Для публикации под выбранную систему подставьте соответствующий RID в обе команды.

```sh
dotnet publish src/Kadr.Desktop/Kadr.Desktop.csproj -c Release -r win-x64 --self-contained -o artifacts/desktop/win-x64
dotnet publish src/Kadr.Cli/Kadr.Cli.csproj -c Release -r win-x64 --self-contained -o artifacts/cli/win-x64
```

| Система | RID |
| --- | --- |
| Windows x64 | `win-x64` |
| Linux x64 | `linux-x64` |
| macOS Apple Silicon | `osx-arm64` |
| macOS Intel | `osx-x64` |

Для Linux запускайте графическое приложение в X11 или XWayland. На macOS команды публикуют исполняемый файл и зависимости. Упакованное приложение `Kadr.app` входит в архив релиза. Архивы macOS подготовлены без нотариализации Apple.

## Android

На машине для сборки нужны нагрузка .NET для Android, Android SDK 36 и JDK 21.

```sh
dotnet workload install android
dotnet build src/Kadr.Android/Kadr.Android.csproj -c Debug
```

Для релиза соберите APK со своим ключом подписи. Укажите путь к хранилищу и псевдоним ключа и задайте пароли через переменные окружения.

```sh
dotnet publish src/Kadr.Android/Kadr.Android.csproj -c Release -p:AndroidKeyStore=true -p:AndroidSigningKeyStore=path/to/my.keystore -p:AndroidSigningKeyAlias=mykey -p:AndroidSigningStorePass=env:KADR_STORE_PASSWORD -p:AndroidSigningKeyPass=env:KADR_KEY_PASSWORD
```

Для обновлений Android используйте тот же ключ подписи. При необходимости укажите пути к SDK и JDK параметрами `AndroidSdkDirectory` и `JavaSdkDirectory`. На Windows можно задать короткий путь к кэшу пакетов NuGet через `NUGET_PACKAGES`.

## iOS

Установите Xcode на Mac и добавьте нагрузку .NET для iOS. Версии Xcode и нагрузки должны быть совместимы. [Требования .NET к Xcode](https://learn.microsoft.com/dotnet/ios/troubleshooting/xcode-requirement) Для симулятора на Apple Silicon используйте `iossimulator-arm64`. Для симулятора на Intel используйте `iossimulator-x64`.

```sh
dotnet workload install ios
dotnet build src/Kadr.iOS/Kadr.iOS.csproj -c Debug -r iossimulator-arm64 -p:EnableCodeSigning=false
```

Для физического устройства подготовьте сертификат и профиль подписи, которые разрешают установку приложения с идентификатором `app.kadr.scanstudio`. Если в профиле указан другой идентификатор, передайте его через свойство `ApplicationId`.

```sh
dotnet publish src/Kadr.iOS/Kadr.iOS.csproj -c Release -r ios-arm64 -p:BuildIpa=true -p:ArchiveOnBuild=true -p:CodesignKey="ИМЯ_СЕРТИФИКАТА" -p:CodesignProvision="ИМЯ_ПРОФИЛЯ"
```

## Релиз на GitHub

Загрузите содержимое папки с исходниками в корень репозитория. Затем создайте релиз с тегом `v1.2.3` на ветке с исходниками и приложите пять файлов сборок из отдельной папки релиза. После публикации они будут доступны через раздел **Скачать** в README. [Инструкция GitHub по созданию релиза](https://docs.github.com/en/repositories/releasing-projects-on-github/managing-releases-in-a-repository)
