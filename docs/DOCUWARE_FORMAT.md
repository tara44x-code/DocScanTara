# نمط حفظ DocuWare 5 (تحليل العينة)

هذا الملف يوثق ما استخرجناه من عينة سلة DocuWare الحقيقية، وهو الأساس الذي يعتمد عليه Doc Scan Tara للتوافق.

## 1. السلة (Basket)

السلة مجلد عادي، مثلاً: `d:\منظومة الارشفة\basket\basket`، ويحتوي:

| الملف | الوظيفة |
|---|---|
| `BASKET.INI` | إعدادات السلة وترتيب الوثائق |
| `DOCUnnnn.eee` | بطاقة وثيقة (XML بترميز UTF-8 وأسطر CRLF) |
| `Dnnnneee.<ext>` | ملف الصورة الفعلي للوثيقة |

### قاعدة التسمية
البطاقة `DOCU1545.001` تقابلها الصورة `D1545001.jpg`:
`D` + رقم الوثيقة (4 أرقام) + الامتداد الرقمي (3 أرقام) + امتداد الصورة.

امتدادات الصور التي ظهرت في العينة: `.jpg`، `.bmp`، `.DWTiff` (وهو TIFF عادي، أبيض وأسود بضغط CCITT G4، 150 DPI).

### BASKET.INI
```ini
[SETTINGS]
COLOR=3
DW5=1
FILLCOUNT=999
UNIQUEID=3497453        ; عداد
DISPLAY_DOCUMENT_COUNT=10
[COLWIDTHS]
0=124 ...
[ORDER]
NOORDER=0
1=DOCU0001.002|31224787|3749015174
```
كل سطر في `[ORDER]` هو: `اسم البطاقة|مفتاح ترتيب|رقم عشوائي/تحقق`.

### بطاقة الوثيقة (DWDocument)
```xml
<DWDocument DW5BasketFileName="DOCU1545.001">
  <FileInfos>
    <ImageInfos>
      <ImageInfo id="0,0,0" nPages="0">
        <FileInfo fileName="d:\...\basket\D1545001.jpg" dwFileName="D1545001.jpg" type="normal" length="578060" />
      </ImageInfo>
    </ImageInfos>
    <ThumbnailInfos>
      <ImageInfo id="0,0,3" nPages="0">
        <FileInfo fileName="thumbnail" dwFileName="thumbnail" type="embedded" length="0" />
      </ImageInfo>
    </ThumbnailInfos>
  </FileInfos>
  <FileDatas>
    <FileDataEntry DictionaryEntryKey="0,0,3">...hex...</FileDataEntry>
  </FileDatas>
  <Section dwguid="GUID" number="0" startPage="0">
    <Metadata version="0">
      <SystemProperties><Flags>2</Flags></SystemProperties>
      <FieldProperties />          ← بيانات الفهرسة (فارغة في السلة)
    </Metadata>
    <Page number="0">
      <Rendition type="original">
        <Content id="0,0,0" pageNumberInFile="0" />
        <Annotation UpdateStatus="Inserted">
          <DW4CheckSum dwCheckSum=".." dwDate=".." dwTime=".." dwImageSize="578060" dwSource="0" source="" />
        </Annotation>
      </Rendition>
      <Rendition type="thumbnail"><Content id="0,0,3" pageNumberInFile="0" /></Rendition>
    </Page>
  </Section>
</DWDocument>
```

### الصورة المصغرة المضمنة (hex)
- ترويسة 32 بايت، 8 أعداد صحيحة little-endian:
  `[32, العرض=64, الارتفاع=92, عمق الألوان=24, ?, 0, ?, حجم البيانات=17664]`
- بعدها بكسلات BGR بـ 24 بت، من الأعلى للأسفل، بعرض 64 بكسل.

### التاريخ والوقت في DW4CheckSum
- `dwDate = (السنة << 16) | (الشهر << 8) | اليوم` ← المثال `132712201` = 2025-07-09
- `dwTime = (الساعة << 24) | (الدقيقة << 16) | (الثانية << 8) | أجزاء الثانية` ← المثال = 10:07:47
- `dwImageSize` = حجم ملف الصورة بالبايت.

## 2. نقاط غير مؤكدة (تحتاج اختبار على DocuWare)
- خوارزمية `dwCheckSum` غير معروفة، والبرنامج يكتب CRC32 لملف الصورة.
- معنى الرقمين في سطور `[ORDER]`، والبرنامج يكتب مفتاح ترتيب أكبر من الموجود.
- طريقة DocuWare في تخزين الوثيقة متعددة الصفحات، والبرنامج يدمج الصفحات في ملف TIFF واحد.
- **الخزانة (الأرشيف النهائي):** بيانات الفهرسة لا تُحفظ في السلة. حسب وثائق DocuWare تُحفظ في قاعدة بيانات الخزانة. نحتاج عينة من مجلد الخزانة لنكتب فيه مباشرة.

## 3. حقول خزانة الوارد (من شاشة الحفظ)
رقم الاضبارة، رقم الكتاب، تاريخ الكتاب، موضوع الكتاب، الجهة الوارد منها الكتاب، اسم الشخص المعني، المرفقات، مجلس تحقيقي، جولات تفتيشية، الملاحظات.

خيارات شاشة الحفظ في DocuWare التي نقلناها: Keep entries (الاحتفاظ بالقيم)، Delete from basket (الحذف من السلة)، Increment automatically (الترقيم التلقائي).

## 4. طريقة التوافق في الإصدار الأول
1. **السلة متوافقة بالكامل:** يقرأ البرنامج سلال DocuWare ويكتب فيها بنفس النمط. يكفي أن تجعل مجلد السلة في الإعدادات هو مجلد سلة DocuWare نفسه.
2. **الأرشيف:** يحفظ البرنامج في أرشيفه الخاص (SQLite + مجلدات)، ومع كل وثيقة يكتب بطاقة `DWDocument` بحقول مملوءة، حتى يسهل الربط أو النقل لاحقاً.


## 5. مكان حفظ الخزانة (File Cabinet) — من عينة حقيقية

كل كتاب مؤرشف بـ DocuWare 5 محفوظ بمجلد خاص داخل مجلد الخزانة (مثل `وارد.000001` أو `File_cab.000001`):

```
<مجلد الكتاب>\
  f0.jpg, f1.jpg ...        ← صفحات الكتاب
  0000000002.xml            ← بطاقة DWDocument بيها كل بيانات الكتاب
```

البطاقة نفس هيكل بطاقة السلة، بس `SystemProperties` و`FieldProperties` مملوءة:

```xml
<SystemProperties>
  <DocID>2</DocID> <PageCount>1</PageCount> <StoreUser>ADMIN</StoreUser>
  <StoreDateTime>2024-12-30T09:16:31</StoreDateTime> ...
</SystemProperties>
<FieldProperties>
  <TextVar field="..." id="1056704">ق15/7</TextVar>                 ← رقم الإضبارة
  <TextVar field="..." id="1056705">32671</TextVar>                ← رقم الكتاب
  <Date    field="..." id="64">2024-12-29T00:00:00</Date>          ← تاريخ الكتاب
  <TextVar field="..." id="1056706">...</TextVar>                  ← موضوع الكتاب
  <TextVar field="..." id="1056707">...</TextVar>                  ← الجهة
  <Keywords name="...">                                            ← حقل متعدد القيم (>>)
    <Keyword value="333"/> <Keyword value="444"/>
  </Keywords>
</FieldProperties>
```

- أسماء الحقول (`field` و`name`) تنحفظ مشوهة (شرطات)، فالربط يصير بالترتيب: حقول النص حسب رقم `id` من الأصغر، والتاريخ لتاريخ الكتاب، وحقول Keywords بترتيب ظهورها (الشخص المعني، بعدها المرفقات).
- الحقل الفارغ ما يُكتب بالبطاقة أصلاً.
- البرنامج (`DwArchiveIndexer`) يقرا هذي البطاقات للقراءة فقط، ويدخل بياناتها بفهرس البحث، والملفات تبقى بمكانها.
