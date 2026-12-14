# GitHub Actions: сборка Windows

Workflow: `.github/workflows/windows-build.yml`.

Запуск: автоматически при push в `main` с изменениями внутри `ParisCommuneRemote/`, либо вручную через Actions → Windows build and publish → Run workflow.

Проверки: restore и Release build всей solution; затем публикация WPF Client и DesktopAgent как self-contained single-file приложений для `win-x64` и `win-arm64`. Результат прикладывается к запуску как artifact `ParisCommuneRemote-Windows-*`.

Важно: workflow пока не проверен реальным запуском GitHub Actions. Он начнёт работать только после загрузки содержимого архива в корень репозитория так, чтобы solution находилась по пути `ParisCommuneRemote/ParisCommuneRemote.sln`. Android-проект намеренно не включён: в текущем архиве нет Gradle Wrapper (`gradlew`), поэтому воспроизводимая Android-сборка ещё не настроена.
