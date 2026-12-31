import Alert from '@mui/material/Alert';
import Button from '@mui/material/Button';
import InputAdornment from '@mui/material/InputAdornment';
import Paper from '@mui/material/Paper';
import Stack from '@mui/material/Stack';
import TextField from '@mui/material/TextField';
import Typography from '@mui/material/Typography';
import { type FormEvent, useRef, useState } from 'react';
import { type CreatedLink, createLink, type FormErrors, type NewLink } from './api';
import { LinkReady } from './LinkReady';
import { publicHost } from './publicHost';

export function NewLinkPage() {
  const [created, setCreated] = useState<CreatedLink>();

  return (
    <Stack spacing={3.5} sx={{ py: { xs: 4, sm: 9 } }}>
      <title>New link – Snipr</title>
      {created ? <LinkReady link={created} /> : <NewLinkForm onCreated={setCreated} />}
    </Stack>
  );
}

function NewLinkForm({ onCreated }: { onCreated: (link: CreatedLink) => void }) {
  const [errors, setErrors] = useState<FormErrors>({});
  const [isSaving, setIsSaving] = useState(false);
  const lastAttempt = useRef({ body: '', key: '' });

  async function submit(event: FormEvent<HTMLFormElement>) {
    event.preventDefault();
    const form = event.currentTarget;

    // The browser reports a half-filled date as empty, and the link would then never expire.
    const day = form.elements.namedItem('expiresAt') as HTMLInputElement;
    if (day.validity.badInput) {
      setErrors({ expiresAt: 'Fill in the whole date, or clear it.' });
      day.focus();
      return;
    }

    const link = readForm(new FormData(form));

    // A retry keeps its key, so if the first attempt did succeed and only the reply was lost, it returns that link.
    const body = JSON.stringify(link);
    if (lastAttempt.current.body !== body) {
      lastAttempt.current = { body, key: crypto.randomUUID() };
    }

    setErrors({});
    setIsSaving(true);
    const result = await createLink(link, lastAttempt.current.key);
    setIsSaving(false);

    if ('link' in result) {
      onCreated(result.link);
      return;
    }

    setErrors(result.errors);
    const firstInvalid = (['url', 'alias', 'expiresAt'] as const).find((name) => result.errors[name]);
    if (firstInvalid) {
      form.querySelector<HTMLInputElement>(`[name=${firstInvalid}]`)?.focus();
    }
  }

  return (
    <>
      <Typography variant="h1">Cut a long link short</Typography>
      {/* The API holds the rules, so the browser's own checks are off and there is one set of messages. */}
      <Paper component="form" noValidate onSubmit={submit} sx={{ p: { xs: 2, sm: 5 }, pt: { xs: 3 } }}>
        <Stack spacing={3}>
          {errors.form && <Alert severity="error">{errors.form}</Alert>}
          <TextField
            name="url"
            type="url"
            label="Long link"
            placeholder="https://"
            fullWidth
            error={!!errors.url}
            helperText={errors.url}
          />
          <Stack direction={{ xs: 'column', sm: 'row' }} spacing={3}>
            <TextField
              name="alias"
              label="Custom ending (optional)"
              sx={{ flex: 3 }}
              error={!!errors.alias}
              helperText={errors.alias ?? '4 to 32 letters, digits, “-” or “_”. Capitals matter.'}
              slotProps={{
                htmlInput: { autoCapitalize: 'none', autoComplete: 'off', spellCheck: false },
                input: {
                  startAdornment: (
                    <InputAdornment position="start" sx={{ mr: 0 }}>
                      {publicHost}/
                    </InputAdornment>
                  ),
                },
              }}
            />
            <TextField
              name="expiresAt"
              type="date"
              label="Last day it works (optional)"
              sx={{ flex: 2 }}
              error={!!errors.expiresAt}
              helperText={errors.expiresAt ?? 'Leave empty to keep it working.'}
              // Without a maximum, Chrome accepts six-digit years, which a Date can't read.
              slotProps={{ htmlInput: { max: '9999-12-31' } }}
            />
          </Stack>
          <Button type="submit" size="large" loading={isSaving} sx={{ alignSelf: 'flex-start', minWidth: 160 }}>
            Shorten link
          </Button>
        </Stack>
      </Paper>
    </>
  );
}

function readForm(form: FormData): NewLink {
  const day = String(form.get('expiresAt'));

  return {
    url: String(form.get('url')).trim(),
    alias: String(form.get('alias')).trim() || undefined,
    // Without a time zone, this is the end of the day where the user is.
    expiresAt: day ? new Date(`${day}T23:59:59`).toISOString() : undefined,
  };
}
