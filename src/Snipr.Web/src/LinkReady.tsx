import Box from '@mui/material/Box';
import Button from '@mui/material/Button';
import Snackbar from '@mui/material/Snackbar';
import Stack from '@mui/material/Stack';
import { keyframes } from '@mui/material/styles';
import Typography from '@mui/material/Typography';
import { useEffect, useRef, useState } from 'react';
import type { CreatedLink } from './api';
import { m3 } from './theme';

const fallAside = keyframes({ from: { transform: 'none' } });
const slideDown = keyframes({ from: { transform: 'translateY(-14px)' } });
const gridLine = 'rgba(0, 81, 66, 0.09) 1px, transparent 1px';

export function LinkReady({ link }: { link: CreatedLink }) {
  const heading = useRef<HTMLHeadingElement>(null);
  const [message, setMessage] = useState('');

  // The form that had focus is gone, so a screen reader would otherwise be left with nothing.
  useEffect(() => heading.current?.focus(), []);

  async function copy() {
    try {
      await navigator.clipboard.writeText(link.shortUrl);
      setMessage('Link copied');
    } catch {
      setMessage('The browser didn’t allow copying. Select the link and copy it.');
    }
  }

  return (
    <>
      <Typography variant="h1" ref={heading} tabIndex={-1} sx={{ outline: 'none' }}>
        Your short link is ready
      </Typography>
      <Box
        sx={{
          p: { xs: 2.5, sm: 6 },
          pt: { xs: 3.5 },
          borderRadius: '28px',
          overflow: 'hidden',
          backgroundColor: m3.primaryContainer,
          backgroundImage: `linear-gradient(${gridLine}), linear-gradient(90deg, ${gridLine})`,
          backgroundSize: '40px 40px',
          '@media (prefers-reduced-motion: reduce)': { '& > *': { animation: 'none !important' } },
        }}
      >
        <Typography
          sx={{
            px: 3,
            py: 1.75,
            overflowWrap: 'anywhere',
            color: m3.onPrimaryContainer,
            backgroundColor: '#D5F9EC',
            transform: 'translate(10px, -6px) rotate(-1.4deg)',
            transformOrigin: 'left bottom',
            animation: `${fallAside} 0.45s ease-out`,
          }}
        >
          {link.url}
        </Typography>
        <Stack
          direction="row"
          useFlexGap
          spacing={2.5}
          sx={{
            mt: 1.5,
            p: 3,
            flexWrap: 'wrap',
            alignItems: 'center',
            justifyContent: 'space-between',
            backgroundColor: 'common.white',
            animation: `${slideDown} 0.45s ease-out`,
          }}
        >
          <Typography
            sx={{
              minWidth: 0,
              fontSize: 'clamp(1.5rem, 4.5vw, 2.125rem)',
              lineHeight: 1.235,
              overflowWrap: 'anywhere',
            }}
          >
            {link.shortUrl.replace(/^https?:\/\//, '')}
          </Typography>
          <Button size="large" onClick={copy}>
            Copy link
          </Button>
        </Stack>
      </Box>
      <Typography color="textSecondary" sx={{ maxWidth: '60ch' }}>
        {link.expiresAt && `It works until the end of ${formatDay(link.expiresAt)}. `}A link can’t be changed or
        deleted, so check where it goes before you share it.
      </Typography>
      <Stack direction="row" useFlexGap spacing={1.5} sx={{ flexWrap: 'wrap' }}>
        <Button color="secondary" href={`/clicks?code=${link.code}`}>
          See clicks
        </Button>
        <Button color="secondary" href="/">
          Shorten another link
        </Button>
      </Stack>
      <Snackbar open={!!message} message={message} autoHideDuration={6000} onClose={() => setMessage('')} />
    </>
  );
}

function formatDay(date: string) {
  return new Date(date).toLocaleDateString('en-GB', { day: 'numeric', month: 'long', year: 'numeric' });
}
