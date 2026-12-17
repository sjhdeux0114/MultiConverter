# MultiConverter

가볍고 빠른 **Windows 네이티브 이미지 · 사운드 · PDF 일괄 변환기**입니다.  
.NET 9 WinForms 기반으로 제작되었으며, 이미지·사운드·PDF 파일을 섞어서 드래그 앤 드롭하면 자동으로 유형을 판별해 원하는 포맷과 파일명으로 한 번에 변환할 수 있습니다.

---

## 주요 기능

- **이미지 · 사운드 · PDF 혼합 일괄 변환**
  - 파일 및 폴더 드래그 앤 드롭 지원 (폴더는 하위 파일까지 자동 탐색)
  - 확장자뿐만 아니라 파일 헤더(매직 바이트)까지 검사해 파일 유형 자동 판별
  - 행별 개별 포맷 지정 및 상단 드롭다운으로 이미지/사운드 일괄 포맷 변경
- **PDF 변환 및 병합 (Windows 내장 PDF 엔진 + 네이티브 PDF 작성기)**
  - **이미지 여러 장 → 1개의 PDF 병합**: 목록의 모든 이미지를 현재 순서대로 하나의 멀티페이지 PDF로 생성
  - **PDF → 여러 장의 이미지 분할**: Windows 10/11 내장 `Windows.Data.Pdf` 엔진으로 각 페이지를 고해상도(200 DPI) `JPG`, `PNG`, `WEBP`로 추출
  - **드래그 앤 드롭 순서 변경**: 목록의 행을 마우스로 드래그하거나 `▲`/`▼` 버튼으로 PDF 페이지 순서와 넘버링 순서를 직관적으로 조정
- **파일명 일괄 변환 & 실시간 미리보기**
  - **문자열 치환 / 삭제**: 지정한 문자열을 원하는 문자열로 변경하거나, 바꿀 문자열을 비워두어 삭제
  - **덧붙이기 & 자동 넘버링 (`#` 태그)**: `#01`(2자리), `#001`(3자리) 등으로 목록 순서에 맞춰 `0`부터 순차 넘버링
  - 목록의 **변환 후 파일명** 컬럼에서 최종 출력 파일명을 실시간으로 확인
- **네이티브 GDI+ · Windows PDF · FFmpeg 하이브리드 엔진**
  - PNG, JPG, BMP, GIF, TIFF, ICO(32비트 투명도 지원) 및 PDF 병합/추출은 별도 외부 프로그램 없이 네이티브로 즉시 변환
  - WEBP, AVIF, HEIC, PSD 및 모든 사운드 포맷은 `ffmpeg.exe`를 통해 고품질 변환
- **안전한 파일 저장**
  - 원본 폴더 저장 또는 별도 출력 폴더 지정
  - 동일 파일명이 이미 존재할 경우 덮어쓰지 않고 `_converted` 접미사를 자동 부여

---

## 파일명 일괄 변환 사용 예시

원본 파일이 `bg_layer1_0_Far_UE5.webp`이고 변환 포맷이 `PNG`일 때:

| 찾을 문자열 | 바꿀 문자열 | 덧붙이기 | 변환 후 파일명 (1번째, 2번째, 3번째...) |
| :--- | :--- | :--- | :--- |
| `_UE5` | *(비움)* | *(비움)* | `bg_layer1_0_Far.png` |
| `_UE5` | `AB` | *(비움)* | `bg_layer1_0_FarAB.png` |
| *(비움)* | *(비움)* | `#01` | `bg_layer1_0_Far_UE5_00.png`, `..._01.png`, `..._02.png` |
| *(비움)* | *(비움)* | `#001` | `bg_layer1_0_Far_UE5_000.png`, `..._001.png`, `..._002.png` |
| `_UE5` | *(비움)* | `#01` | `bg_layer1_0_Far_00.png`, `..._01.png`, `..._02.png` |

> **참고**: `#` 태그는 뒤따르는 숫자 길이만큼 0으로 패딩(`#01` → 2자리, `#001` → 3자리)되어 `0`부터 증가합니다.

---

## 지원 포맷

| 구분 | 입력 포맷 | 출력 포맷 |
| :--- | :--- | :--- |
| **이미지** | PNG, JPG/JPEG, WEBP, BMP, GIF, TIFF, ICO, HEIC/HEIF, AVIF, TGA, PSD, DDS, JP2, JXL, QOI 등 | `JPG`, `PNG`, `WEBP`, `BMP`, `GIF`, `TIFF`, `ICO`, `AVIF`, **`PDF` (여러 장 병합)** |
| **PDF** | PDF | `JPG`, `PNG`, `WEBP` (페이지별 분할 출력) |
| **사운드** | MP3, WAV, FLAC, OGG, M4A, AAC, WMA, OPUS, AIFF, AMR, AC3, MKA, APE 등 | `MP3`, `WAV`, `FLAC`, `OGG`, `M4A`, `AAC`, `OPUS`, `WMA` |

---

## 요구 사항

- **OS**: Windows 10 / 11 (x64)
- **런타임 / SDK**: .NET 9.0 Desktop Runtime (빌드 시 .NET 9.0 SDK 필요)
- **FFmpeg** *(선택, 사운드 및 WEBP/AVIF/HEIC 변환 시 필요)*:
  - `ffmpeg.exe`가 시스템 `PATH`에 등록되어 있거나 `MultiConverter.exe`와 같은 폴더에 있으면 자동으로 인식합니다.

---

## 다운로드 및 설치

- **Windows 설치 파일 (권장)**: [GitHub Releases](https://github.com/sjhdeux0114/MultiConverter/releases/latest)에서 `MultiConverter_Setup_v1.2.0.exe`를 다운로드해 실행하세요. (.NET 9 런타임이 포함되어 별도 설치가 필요 없습니다.)

---

## 빌드 및 실행

### Windows 인스톨러 빌드 (Inno Setup 6 필요)
```bat
build_installer.bat
```
빌드가 완료되면 `dist\installer\MultiConverter_Setup_v1.2.0.exe`가 생성됩니다.

### 단일 실행 파일(Single-File EXE) 빌드
```bat
build.bat
```
빌드가 완료되면 `dist\MultiConverter.exe`가 생성됩니다.

### 개발 모드 실행
```bash
dotnet run
```

### 내장 셀프 테스트 실행
```bash
dist\MultiConverter.exe --selftest
```
이미지/사운드 변환, 파일명 일괄 치환 및 넘버링, 내장 아이콘 리소스를 자동으로 검증합니다 (정상 통과 시 종료 코드 `0`).

---

## 프로젝트 구조

```text
MultiConverter/
├── Assets/
│   └── app.ico                 # 앱 아이콘 (16~256px 멀티 해상도)
├── Models/
│   └── FileItem.cs             # 파일 항목, 변환 상태, 포맷 카탈로그 모델
├── Services/
│   ├── MediaDetector.cs        # 확장자 및 매직 바이트 기반 미디어 판별
│   ├── MediaConverter.cs       # GDI+ / Windows PDF / FFmpeg 변환 엔진
│   ├── PdfService.cs           # 이미지 → PDF 병합 및 PDF → 이미지 분할 서비스
│   └── FileNameTransformer.cs  # 파일명 일괄 치환 및 # 넘버링 변환기
├── installer/
│   └── MultiConverter.iss      # Inno Setup 6 Windows 인스톨러 스크립트
├── MainForm.cs                 # 메인 WinForms UI, 드래그 순서 변경 및 실시간 미리보기
├── Program.cs                  # 진입점 및 --selftest 러너
├── MultiConverter.csproj       # .NET 9 프로젝트 설정
├── build.bat                   # 단일 실행 파일 배포 스크립트
└── build_installer.bat         # Windows 인스톨러 빌드 스크립트
```
