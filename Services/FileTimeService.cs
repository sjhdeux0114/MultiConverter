using MultiConverter.Models;

namespace MultiConverter.Services;

public sealed record FileTimeApplySummary(int SuccessCount, int FailedCount, List<string> Errors);

public static class FileTimeService
{
    public static (DateTime Created, DateTime Modified, DateTime Accessed) ReadTimestamps(string filePath, bool useGmt)
    {
        return useGmt
            ? (File.GetCreationTimeUtc(filePath), File.GetLastWriteTimeUtc(filePath), File.GetLastAccessTimeUtc(filePath))
            : (File.GetCreationTime(filePath), File.GetLastWriteTime(filePath), File.GetLastAccessTime(filePath));
    }

    public static FileTimeApplySummary Apply(IReadOnlyList<string> filePaths, FileTimeSettings settings)
    {
        int success = 0;
        int failed = 0;
        var errors = new List<string>();

        for (int i = 0; i < filePaths.Count; i++)
        {
            string path = filePaths[i];
            try
            {
                if (!File.Exists(path) && !Directory.Exists(path))
                    throw new FileNotFoundException("파일을 찾을 수 없습니다.", path);

                ApplySingleFile(path, settings, i);
                success++;
            }
            catch (Exception ex)
            {
                failed++;
                errors.Add($"{Path.GetFileName(path)}: {ex.Message}");
            }
        }

        return new FileTimeApplySummary(success, failed, errors);
    }

    private static void ApplySingleFile(string path, FileTimeSettings settings, int index)
    {
        FileAttributes originalAttrs = File.GetAttributes(path);
        bool wasReadOnly = (originalAttrs & FileAttributes.ReadOnly) == FileAttributes.ReadOnly;

        // Windows does not allow changing timestamps on read-only files directly
        if (wasReadOnly)
            File.SetAttributes(path, originalAttrs & ~FileAttributes.ReadOnly);

        try
        {
            bool useGmt = settings.UseGmt;
            var (curCreated, curModified, curAccessed) = ReadTimestamps(path, useGmt);

            DateTime newCreated = curCreated;
            DateTime newModified = curModified;
            DateTime newAccessed = curAccessed;
            bool updateCreated = false;
            bool updateModified = false;
            bool updateAccessed = false;

            if (settings.CopyTimeEnabled)
            {
                DateTime sourceTime = settings.CopySource switch
                {
                    TimeField.Created => curCreated,
                    TimeField.Modified => curModified,
                    TimeField.Accessed => curAccessed,
                    _ => curModified
                };

                if (settings.CopyToCreated)
                {
                    newCreated = sourceTime;
                    updateCreated = true;
                }
                if (settings.CopyToModified)
                {
                    newModified = sourceTime;
                    updateModified = true;
                }
                if (settings.CopyToAccessed)
                {
                    newAccessed = sourceTime;
                    updateAccessed = true;
                }
            }
            else
            {
                if (TryComputeNewTime(curCreated, settings.Created, settings.SequenceMode, index, useGmt, out DateTime c))
                {
                    newCreated = c;
                    updateCreated = true;
                }
                if (TryComputeNewTime(curModified, settings.Modified, settings.SequenceMode, index, useGmt, out DateTime m))
                {
                    newModified = m;
                    updateModified = true;
                }
                if (TryComputeNewTime(curAccessed, settings.Accessed, settings.SequenceMode, index, useGmt, out DateTime a))
                {
                    newAccessed = a;
                    updateAccessed = true;
                }
            }

            if (useGmt)
            {
                if (updateCreated) File.SetCreationTimeUtc(path, DateTime.SpecifyKind(newCreated, DateTimeKind.Utc));
                if (updateModified) File.SetLastWriteTimeUtc(path, DateTime.SpecifyKind(newModified, DateTimeKind.Utc));
                if (updateAccessed) File.SetLastAccessTimeUtc(path, DateTime.SpecifyKind(newAccessed, DateTimeKind.Utc));
            }
            else
            {
                if (updateCreated) File.SetCreationTime(path, DateTime.SpecifyKind(newCreated, DateTimeKind.Local));
                if (updateModified) File.SetLastWriteTime(path, DateTime.SpecifyKind(newModified, DateTimeKind.Local));
                if (updateAccessed) File.SetLastAccessTime(path, DateTime.SpecifyKind(newAccessed, DateTimeKind.Local));
            }
        }
        finally
        {
            FileAttributes targetAttrs = originalAttrs;
            targetAttrs = ApplyAttributeAction(targetAttrs, FileAttributes.Archive, settings.Archive);
            targetAttrs = ApplyAttributeAction(targetAttrs, FileAttributes.ReadOnly, settings.ReadOnly);
            targetAttrs = ApplyAttributeAction(targetAttrs, FileAttributes.Temporary, settings.Temporary);
            targetAttrs = ApplyAttributeAction(targetAttrs, FileAttributes.Hidden, settings.Hidden);
            targetAttrs = ApplyAttributeAction(targetAttrs, FileAttributes.System, settings.System);

            if (targetAttrs != (wasReadOnly ? originalAttrs & ~FileAttributes.ReadOnly : originalAttrs))
                File.SetAttributes(path, targetAttrs);
        }
    }

    private static bool TryComputeNewTime(
        DateTime current,
        TimestampRule rule,
        bool sequenceMode,
        int index,
        bool useGmt,
        out DateTime result)
    {
        result = current;
        if (!rule.DateEnabled && !rule.TimeEnabled && !rule.AddEnabled)
            return false;

        DateTime specified = rule.GetCombinedDateTime();
        DateTime baseTime = new(
            rule.DateEnabled ? specified.Year : current.Year,
            rule.DateEnabled ? specified.Month : current.Month,
            rule.DateEnabled ? specified.Day : current.Day,
            rule.TimeEnabled ? specified.Hour : current.Hour,
            rule.TimeEnabled ? specified.Minute : current.Minute,
            rule.TimeEnabled ? specified.Second : current.Second,
            rule.TimeEnabled ? 0 : current.Millisecond,
            useGmt ? DateTimeKind.Utc : DateTimeKind.Local);

        if (rule.AddEnabled && rule.AddAmount != 0)
        {
            int multiplier = sequenceMode ? index : 1;
            int totalOffset = rule.AddAmount * multiplier;
            baseTime = AddOffset(baseTime, totalOffset, rule.AddUnit);
        }

        result = baseTime;
        return true;
    }

    private static DateTime AddOffset(DateTime dt, int amount, TimeOffsetUnit unit)
    {
        return unit switch
        {
            TimeOffsetUnit.Seconds => dt.AddSeconds(amount),
            TimeOffsetUnit.Minutes => dt.AddMinutes(amount),
            TimeOffsetUnit.Hours => dt.AddHours(amount),
            TimeOffsetUnit.Days => dt.AddDays(amount),
            TimeOffsetUnit.Months => dt.AddMonths(amount),
            TimeOffsetUnit.Years => dt.AddYears(amount),
            _ => dt
        };
    }

    private static FileAttributes ApplyAttributeAction(
        FileAttributes current,
        FileAttributes flag,
        AttributeAction action)
    {
        return action switch
        {
            AttributeAction.Set => current | flag,
            AttributeAction.Clear => current & ~flag,
            _ => current
        };
    }
}
