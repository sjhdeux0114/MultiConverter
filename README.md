# MultiConverter

가볍고 빠른 **Windows 네이티브 이미지 · 사운드 · PDF · 문서(HWPX) 일괄 변환기 & 간단 오디오 멀티트랙 편집기**입니다.  
.NET 9 WinForms 기반으로 제작되었으며, 파일을 섞어서 드래그 앤 드롭하면 자동으로 유형을 판별해 원하는 포맷과 파일명으로 한 번에 변환할 수 있습니다.

---

## 주요 기능

- **이미지 · 사운드 · PDF · 문서(HWPX) 혼합 일괄 변환**
  - 파일 및 폴더 드래그 앤 드롭 지원 (폴더는 하위 파일까지 자동 탐색)
  - 확장자뿐만 아니라 파일 헤더(매직 바이트)까지 검사해 파일 유형 자동 판별
  - 행별 개별 포맷 지정 및 상단 드롭다운으로 이미지/사운드 일괄 포맷 변경
  - **창 크기 · 위치 · 최대화 상태 자동 기억** (다음 실행 시 그대로 복원, 모니터 변경 시 안전 보정)
- **문서 변환 (`HWPX` ↔ `HWP` ↔ `DOCX`)**
  - **`HWPX` → `DOCX`**: 별도 오피스 없이 내장 순수 .NET OWPML → OOXML 변환기로 즉시 변환 (단락, 줄바꿈, 탭, 문자 서식, 표/`colSpan`, 삽입 이미지 보존)
  - **`HWPX` → `HWP` / `HWP` ↔ `DOCX` / `DOCX` ↔ `HWPX`**: 한컴오피스 한글 COM(`HWPFrame.HwpObject`)으로 변환 (`HWP → DOCX`는 임시 HWPX 경유 후 내장 변환기 사용)
- **오디오 멀티트랙 편집기 (모던 다크 스튜디오 UI)**
  - **구간 편집 & 멀티트랙 배치**: 타임라인 클립 드래그로 시작 위치 이동, 양끝 핸들로 자르기(Trim)
  - **곡선형 페이드 인/아웃 (`qsin`)**: `Ctrl` + 클립 왼쪽/오른쪽 끝 드래그로 부드러운 페이드 조절
  - **트랙별 인라인 볼륨 슬라이더 (0~200%)**, 마스터 볼륨, 뮤트(M)/솔로(S)
  - **5밴드 EQ** (`60Hz`, `230Hz`, `910Hz`, `3.6kHz`, `14kHz`) 및 프리셋 지원
  - **참조 동영상 싱크 재생**: 타임라인 상단 필름스트립(프레임 썸네일) & 우측 미리보기 창, 동영상 오디오 스트림 자동 연동(파형 표시 및 바운싱 포함/뮤트/편집 가능), 영상 바 **우클릭 메뉴(앞부분 자르기 / 뒷부분 삭제 / 전체 복원 / 영상 제거)**
  - **단일 파일 바운싱** (`MP3`, `WAV`, `FLAC`, `OGG`, `M4A`, `AAC`, `OPUS`, `WMA`)
  - **프로젝트 저장 / 불러오기 (`.mcproj`)**, 실행 취소 (`Ctrl+Z`, 최대 3단계), `Ctrl` + 마우스 휠 줌 인/아웃, 접이식 하단 편집 패널(기본값: 닫힘)
- **PDF 변환 및 병합 (Windows 내장 PDF 엔진 + 네이티브 PDF 작성기)**
  - **이미지 여러 장 → 1개의 PDF 병합**: 목록의 모든 이미지를 현재 순서대로 하나의 멀티페이지 PDF로 생성
  - **PDF → 여러 장의 이미지 분할**: Windows 10/11 내장 `Windows.Data.Pdf` 엔진으로 각 페이지를 고해상도(200 DPI) `JPG`, `PNG`, `WEBP`로 추출
  - **드래그 앤 드롭 순서 변경**: 목록의 행을 마우스로 드래그하거나 `▲`/`▼` 버튼으로 PDF 페이지 순서와 넘버링 순서를 직관적으로 조정
- **파일명 일괄 변환 & 실시간 미리보기**
  - **문자열 치환 / 삭제**: 지정한 문자열을 원하는 문자열로 변경하거나, 바꿀 문자열을 비워두어 삭제
  - **덧붙이기 & 자동 넘버링 (`#` 태그)**: `#01`(2자리), `#001`(3자리) 등으로 목록 순서에 맞춰 `0`부터 순차 넘버링
- **파일 날짜 / 속성 일괄 변경**
  - 만든 날짜, 수정한 날짜, 액세스한 날짜 및 파일 속성 일괄 변경 지원

---

## 지원 포맷

| 구분 | 입력 포맷 | 출력 포맷 |
| :--- | :--- | :--- |
| **이미지** | PNG, JPG/JPEG, WEBP, BMP, GIF, TIFF, ICO, HEIC/HEIF, AVIF, TGA, PSD, DDS, JP2, JXL, QOI 등 | `JPG`, `PNG`, `WEBP`, `BMP`, `GIF`, `TIFF`, `ICO`, `AVIF`, **`PDF` (여러 장 병합)** |
| **PDF** | PDF | `JPG`, `PNG`, `WEBP` (페이지별 분할 출력) |
| **문서** | HWPX, HWP, DOCX | `HWP`, `DOCX`, `HWPX` *(HWP/DOCX 입력 및 HWP/HWPX 출력은 한컴오피스 필요)* |
| **사운드** | MP3, WAV, FLAC, OGG, M4A, AAC, WMA, OPUS, AIFF, AMR, AC3, MKA, APE 등 | `MP3`, `WAV`, `FLAC`, `OGG`, `M4A`, `AAC`, `OPUS`, `WMA` |

---

## 요구 사항

- **OS**: Windows 10 / 11 (x64)
- **런타임 / SDK**: .NET 9.0 Desktop Runtime (소스 빌드 시 .NET 9.0 SDK 필요)
- **FFmpeg** *(선택, 사운드 변환·오디오 편집기·WEBP/AVIF/HEIC 변환 시 필요)*:
  - `ffmpeg.exe`가 시스템 `PATH`에 등록되어 있거나 `MultiConverter.exe`와 같은 폴더에 있으면 자동으로 인식합니다.
- **한컴오피스 한글** *(선택, `HWPX` → `HWP` 변환 시 필요)*

---

## 다운로드 및 설치

- **Windows 설치 파일 (권장)**: [GitHub Releases](https://github.com/sjhdeux0114/MultiConverter/releases/latest)에서 `MultiConverter_Setup_v1.4.0.exe`를 다운로드해 실행하세요. (.NET 9 런타임이 포함되어 별도 설치가 필요 없습니다.)

---

## 빌드 및 실행

### Windows 인스톨러 빌드 (Inno Setup 6 필요)
```bat
build_installer.bat
```
빌드가 완료되면 `dist\installer\MultiConverter_Setup_v1.4.0.exe`가 생성됩니다.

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
이미지/사운드/PDF/문서(HWPX→DOCX) 변환, 파일명 일괄 치환 및 넘버링, 오디오 멀티트랙 프로젝트 저장/불러오기 및 바운싱을 자동으로 검증합니다 (정상 통과 시 종료 코드 `0`).
