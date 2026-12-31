import Alert from '@mui/material/Alert';
import AppBar from '@mui/material/AppBar';
import Box from '@mui/material/Box';
import Container from '@mui/material/Container';
import Link from '@mui/material/Link';
import Toolbar from '@mui/material/Toolbar';
import { lazy, type ReactNode, Suspense } from 'react';
import { NewLinkPage } from './NewLinkPage';

// Loaded only when opened, because the chart library is larger than the rest of the app.
const ClicksPage = lazy(() => import('./ClicksPage').catch(() => ({ default: LoadFailed })));

// Two pages with ordinary links between them, so the browser does the routing and no router is needed.
export function App() {
  const showsClicks = window.location.pathname === '/clicks';

  return (
    <>
      <AppBar
        position="static"
        elevation={0}
        color="transparent"
        sx={{ borderBottom: 1, borderColor: 'divider', borderRadius: 0 }}
      >
        <Container maxWidth="md">
          <Toolbar disableGutters sx={{ minHeight: 64, justifyContent: 'space-between' }}>
            <Link
              href="/"
              underline="none"
              color="textPrimary"
              sx={{
                display: 'flex',
                alignItems: 'center',
                gap: 1.25,
                minHeight: 44,
                fontSize: '1.375rem',
                fontWeight: 500,
              }}
            >
              <img src="/icon.svg" alt="" width={26} height={26} />
              Snipr
            </Link>
            <Box component="nav" aria-label="Main" sx={{ display: 'flex', gap: 5 }}>
              <PageLink href="/" isCurrent={!showsClicks}>
                New link
              </PageLink>
              <PageLink href="/clicks" isCurrent={showsClicks}>
                Clicks
              </PageLink>
            </Box>
          </Toolbar>
        </Container>
      </AppBar>
      <Container component="main" maxWidth="md">
        {showsClicks ? (
          <Suspense fallback={<Box sx={{ minHeight: '100vh' }} />}>
            <ClicksPage />
          </Suspense>
        ) : (
          <NewLinkPage />
        )}
      </Container>
    </>
  );
}

// Material UI's tabs look like this, but a screen reader would announce tabs, and these are links to pages.
function PageLink({ href, isCurrent, children }: { href: string; isCurrent: boolean; children: ReactNode }) {
  return (
    <Link
      href={href}
      underline="none"
      aria-current={isCurrent ? 'page' : undefined}
      color={isCurrent ? 'primary' : 'textSecondary'}
      sx={{
        position: 'relative',
        lineHeight: '64px',
        fontSize: '0.875rem',
        fontWeight: 500,
        '&[aria-current]::after': {
          content: '""',
          position: 'absolute',
          inset: 'auto 0 0',
          height: 3,
          borderRadius: '3px 3px 0 0',
          backgroundColor: 'primary.main',
        },
      }}
    >
      {children}
    </Link>
  );
}

// A page that was open during a release asks for a file that no longer exists.
function LoadFailed() {
  return (
    <Alert severity="error" sx={{ my: 4 }}>
      This page couldn’t be loaded. Reload it to try again.
    </Alert>
  );
}
